using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Saturn.Core.Models;
using Saturn.Core.Routing;
using Saturn.Routing;

namespace Saturn.Tests;

public class RouterTests
{
    [Fact]
    public async Task Proxy_Route_Forwards_Through_Upstream_Socks()
    {
        await using var echo = new EchoServer();
        await using var upstream = new FakeSocksUpstream();
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Proxy,
            BypassPrivateNetworks = false,
        });
        await router.StartAsync();

        var (client, stream, reply) = await SocksConnectAsync(router.LocalEndpoint!.Port,
            Socks5AddressFor(echo.Port));
        using (client)
        {
            Assert.Equal(Socks5.ReplySucceeded, reply);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("hello"));
            var buffer = new byte[5];
            await ReadExactAsync(stream, buffer);
            Assert.Equal("hello", Encoding.UTF8.GetString(buffer));
            await WaitUntilAsync(() => router.Stats.BytesUp >= 5 && router.Stats.BytesDown >= 5);
            Assert.True(router.Stats.BytesDown >= 5);
        }

        Assert.Equal(1, upstream.RequestCount);
        Assert.Equal(1, router.Stats.ProxyHits);
        await WaitUntilAsync(() => router.Stats.BytesUp >= 5 && router.Stats.BytesDown >= 5);
        Assert.True(router.Stats.BytesUp >= 5);
        Assert.True(router.Stats.BytesDown >= 5);
    }

    [Fact]
    public async Task Block_Rule_Rejects_Connection()
    {
        await using var echo = new EchoServer();
        await using var upstream = new FakeSocksUpstream();
        var rules = new List<RoutingRule>
        {
            new() { Target = RuleTargetType.DomainSuffix, Value = "blocked.test", Action = RuleAction.Block },
        };
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Proxy,
            BypassPrivateNetworks = false,
        }, rules);
        await router.StartAsync();

        var target = new Socks5Address { Atyp = 0x03, Host = "blocked.test", Port = 443 };
        var (client, _, reply) = await SocksConnectAsync(router.LocalEndpoint!.Port, target);
        client.Dispose();

        Assert.Equal(Socks5.ReplyNotAllowed, reply);
        Assert.Equal(1, router.Stats.BlockedHits);
        Assert.Equal(0, upstream.RequestCount);
    }

    [Fact]
    public async Task Direct_Route_Connects_Without_Upstream()
    {
        await using var echo = new EchoServer();
        await using var upstream = new FakeSocksUpstream();
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Direct,
            BypassPrivateNetworks = false,
        });
        await router.StartAsync();

        var (client, stream, reply) = await SocksConnectAsync(router.LocalEndpoint!.Port,
            Socks5AddressFor(echo.Port));
        using (client)
        {
            Assert.Equal(Socks5.ReplySucceeded, reply);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("direct"));
            var buffer = new byte[6];
            await ReadExactAsync(stream, buffer);
            Assert.Equal("direct", Encoding.UTF8.GetString(buffer));
        }

        Assert.Equal(0, upstream.RequestCount);
        Assert.Equal(1, router.Stats.DirectHits);
    }

    [Fact]
    public async Task Process_Rule_Is_Applied_To_Incoming_Connection()
    {
        await using var echo = new EchoServer();
        await using var upstream = new FakeSocksUpstream();
        var process = Process.GetCurrentProcess().ProcessName;
        var rules = new List<RoutingRule>
        {
            new() { Target = RuleTargetType.ProcessName, Value = process, Action = RuleAction.Block },
        };
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Proxy,
            BypassPrivateNetworks = false,
        }, rules);
        await router.StartAsync();

        var (client, _, reply) = await SocksConnectAsync(router.LocalEndpoint!.Port,
            Socks5AddressFor(echo.Port));
        client.Dispose();
        Assert.Equal(Socks5.ReplyNotAllowed, reply);
        Assert.Equal(1, router.Stats.BlockedHits);
    }

    [Fact]
    public async Task Http_Connect_Tunnel_Works_On_Mixed_Port()
    {
        await using var echo = new EchoServer();
        await using var upstream = new FakeSocksUpstream();
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Proxy,
            BypassPrivateNetworks = false,
        });
        await router.StartAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, router.LocalEndpoint!.Port);
        var stream = client.GetStream();
        var request = $"CONNECT 127.0.0.1:{echo.Port} HTTP/1.1\r\nHost: 127.0.0.1:{echo.Port}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        var header = await ReadHttpHeaderAsync(stream);
        Assert.Contains("200", header);
        await stream.WriteAsync(Encoding.UTF8.GetBytes("tunnel"));
        var buffer = new byte[6];
        await ReadExactAsync(stream, buffer);
        Assert.Equal("tunnel", Encoding.UTF8.GetString(buffer));
        Assert.Equal(1, upstream.RequestCount);
    }

    [Fact]
    public async Task Http_Get_Request_Is_Rewritten_And_Proxied()
    {
        await using var http = new HttpServer();
        await using var upstream = new FakeSocksUpstream();
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Proxy,
            BypassPrivateNetworks = false,
        });
        await router.StartAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, router.LocalEndpoint!.Port);
        var stream = client.GetStream();
        var request = $"GET http://127.0.0.1:{http.Port}/hello?x=1 HTTP/1.1\r\n" +
                      $"Host: 127.0.0.1:{http.Port}\r\nProxy-Connection: keep-alive\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        var response = await ReadHttpHeaderAsync(stream);
        Assert.Contains("200", response);
        var body = new byte[5];
        await ReadExactAsync(stream, body);
        Assert.Equal("hello", Encoding.ASCII.GetString(body));
        Assert.Equal("/hello?x=1", http.LastRequestLine?.Split(' ')[1]);
        Assert.Equal(1, upstream.RequestCount);
    }

    [Fact]
    public async Task Http_Blocked_Target_Returns_403()
    {
        await using var upstream = new FakeSocksUpstream();
        var rules = new List<RoutingRule>
        {
            new() { Target = RuleTargetType.DomainSuffix, Value = "blocked.test", Action = RuleAction.Block },
        };
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Proxy,
            BypassPrivateNetworks = false,
        }, rules);
        await router.StartAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, router.LocalEndpoint!.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            "GET http://blocked.test/ HTTP/1.1\r\nHost: blocked.test\r\n\r\n"));
        var response = await ReadHttpHeaderAsync(stream);
        Assert.Contains("403", response);
        Assert.Equal(0, upstream.RequestCount);
    }

    [Fact]
    public async Task Udp_Associate_Direct_Relays_Datagrams()
    {
        await using var echo = new UdpEchoServer();
        await using var upstream = new FakeSocksUpstream();
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Direct,
            BypassPrivateNetworks = false,
            EnableUdp = true,
        });
        await router.StartAsync();

        using var control = new TcpClient();
        await control.ConnectAsync(IPAddress.Loopback, router.LocalEndpoint!.Port);
        var stream = control.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 0 });
        var greeting = new byte[2];
        await ReadExactAsync(stream, greeting);
        await stream.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 });
        var reply = new byte[3];
        await ReadExactAsync(stream, reply);
        Assert.Equal(Socks5.ReplySucceeded, reply[1]);
        var bound = await Socks5Address.ReadAsync(stream, CancellationToken.None);
        var relay = new IPEndPoint(bound.Address ?? IPAddress.Loopback, bound.Port);

        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var payload = Encoding.UTF8.GetBytes("ping");
        var datagram = UdpSocks.Build(payload, new IPEndPoint(IPAddress.Loopback, echo.Port));
        await udp.SendAsync(datagram, datagram.Length, relay);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var response = await udp.ReceiveAsync(timeout.Token);
        Assert.True(UdpSocks.TryParse(response.Buffer, out var source, out var headerLength, out _));
        Assert.Equal(echo.Port, source.Port);
        Assert.Equal("pong:ping", Encoding.UTF8.GetString(response.Buffer, headerLength,
            response.Buffer.Length - headerLength));
        Assert.Equal(1, router.Stats.DirectHits);
    }

    [Fact]
    public async Task Udp_Associate_Proxy_Relays_Through_Upstream_Socks()
    {
        await using var echo = new UdpEchoServer();
        await using var upstream = new FakeSocksUpstream();
        await using var router = CreateRouter(upstream.Port, new RoutingSettings
        {
            FinalAction = RuleAction.Proxy,
            BypassPrivateNetworks = false,
            EnableUdp = true,
        });
        await router.StartAsync();

        using var control = new TcpClient();
        await control.ConnectAsync(IPAddress.Loopback, router.LocalEndpoint!.Port);
        var stream = control.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 0 });
        var greeting = new byte[2];
        await ReadExactAsync(stream, greeting);
        await stream.WriteAsync(new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, 0, 0 });
        var reply = new byte[3];
        await ReadExactAsync(stream, reply);
        var bound = await Socks5Address.ReadAsync(stream, CancellationToken.None);
        var relay = new IPEndPoint(bound.Address ?? IPAddress.Loopback, bound.Port);

        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var datagram = UdpSocks.Build(Encoding.UTF8.GetBytes("vpn-ping"),
            new IPEndPoint(IPAddress.Loopback, echo.Port));
        await udp.SendAsync(datagram, datagram.Length, relay);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var response = await udp.ReceiveAsync(timeout.Token);
        Assert.True(UdpSocks.TryParse(response.Buffer, out var source, out var headerLength, out _));
        Assert.Equal(echo.Port, source.Port);
        Assert.Equal("pong:vpn-ping", Encoding.UTF8.GetString(response.Buffer, headerLength,
            response.Buffer.Length - headerLength));
        Assert.Equal(1, router.Stats.ProxyHits);
    }

    [Fact]
    public void Udp_Header_Roundtrip()
    {
        var payload = Encoding.UTF8.GetBytes("dns-payload");
        var datagram = UdpSocks.Build(payload, new IPEndPoint(IPAddress.Parse("8.8.8.8"), 53));
        Assert.True(UdpSocks.TryParse(datagram, out var target, out var headerLength, out var fragment));
        Assert.Equal(0, fragment);
        Assert.Equal("8.8.8.8", target.Host);
        Assert.Equal(53, target.Port);
        Assert.Equal(headerLength, datagram.Length - payload.Length);
        Assert.Equal(payload, datagram[headerLength..]);

        var domainDatagram = new List<byte> { 0, 0, 0, 3, 11 };
        domainDatagram.AddRange(Encoding.UTF8.GetBytes("example.com"));
        domainDatagram.AddRange(new byte[] { 0x01, 0xBB, 9, 9 });
        Assert.True(UdpSocks.TryParse(domainDatagram.ToArray(), out var domain, out var header, out _));
        Assert.Equal("example.com", domain.Host);
        Assert.Equal(443, domain.Port);
        Assert.Equal(domainDatagram.Count - 2, header);
    }

    private static SocksRouter CreateRouter(int upstreamPort, RoutingSettings settings,
        IEnumerable<RoutingRule>? rules = null) =>
        new(new SocksRouterOptions
        {
            ListenAddress = "127.0.0.1",
            ListenPort = 0,
            UpstreamHost = "127.0.0.1",
            UpstreamPort = upstreamPort,
            EnableUdp = true,
            MatcherFactory = () => new RuleMatcher((rules ?? []).ToList(), settings),
            ProcessResolver = new CurrentProcessResolver(),
        });

    private static Socks5Address Socks5AddressFor(int port) => new()
    {
        Atyp = 0x01,
        Address = IPAddress.Loopback,
        Host = "127.0.0.1",
        Port = port,
    };

    private static async Task<(TcpClient Client, NetworkStream Stream, byte Reply)> SocksConnectAsync(int port,
        Socks5Address target)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        var stream = client.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 0 });
        var greeting = new byte[2];
        await ReadExactAsync(stream, greeting);
        Assert.Equal(5, greeting[0]);
        Assert.Equal(0, greeting[1]);

        using var request = new MemoryStream();
        request.WriteByte(5);
        request.WriteByte(1);
        request.WriteByte(0);
        if (target.Address != null)
        {
            request.WriteByte(target.Address.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)4 : (byte)1);
            request.Write(target.Address.GetAddressBytes());
        }
        else
        {
            var host = Encoding.UTF8.GetBytes(target.Host);
            request.WriteByte(3);
            request.WriteByte((byte)host.Length);
            request.Write(host);
        }
        request.WriteByte((byte)(target.Port >> 8));
        request.WriteByte((byte)target.Port);
        await stream.WriteAsync(request.ToArray());

        var header = new byte[3];
        await ReadExactAsync(stream, header);
        var bound = await Socks5Address.ReadAsync(stream, CancellationToken.None);
        _ = bound;
        return (client, stream, header[1]);
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset));
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    private static async Task<string> ReadHttpHeaderAsync(Stream stream)
    {
        var data = new List<byte>();
        var buffer = new byte[1];
        while (data.Count < 128 * 1024)
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0) break;
            data.Add(buffer[0]);
            if (data.Count >= 4 && data[^4] == '\r' && data[^3] == '\n' && data[^2] == '\r' && data[^1] == '\n')
                break;
        }
        return Encoding.Latin1.GetString(data.ToArray());
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
    }

    private sealed class EchoServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        public EchoServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        var stream = client.GetStream();
                        var buffer = new byte[4096];
                        try
                        {
                            while (true)
                            {
                                var read = await stream.ReadAsync(buffer, _cts.Token);
                                if (read == 0) break;
                                await stream.WriteAsync(buffer.AsMemory(0, read), _cts.Token);
                            }
                        }
                        catch { /* closed */ }
                    }
                });
            }
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class UdpEchoServer : IAsyncDisposable
    {
        private readonly UdpClient _udp;
        private readonly CancellationTokenSource _cts = new();

        public UdpEchoServer()
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            Port = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        var result = await _udp.ReceiveAsync(_cts.Token);
                        var body = Encoding.UTF8.GetBytes("pong:" + Encoding.UTF8.GetString(result.Buffer));
                        await _udp.SendAsync(body, body.Length, result.RemoteEndPoint);
                    }
                }
                catch { /* closed */ }
            });
        }

        public int Port { get; }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _udp.Dispose();
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class HttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private string? _lastRequestLine;

        public HttpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }
        public string? LastRequestLine => Volatile.Read(ref _lastRequestLine);

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            var stream = client.GetStream();
                            var header = await ReadHttpHeaderAsync(stream);
                            var lines = header.Split("\r\n");
                            Volatile.Write(ref _lastRequestLine, lines.FirstOrDefault());
                            var body = Encoding.ASCII.GetBytes(
                                "HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello");
                            await stream.WriteAsync(body, _cts.Token);
                        }
                        catch { /* closed */ }
                    }
                });
            }
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeSocksUpstream : IAsyncDisposable    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private int _requests;

        public FakeSocksUpstream()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }
        public int RequestCount => Volatile.Read(ref _requests);

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => Handle(client));
            }
        }

        private async Task Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var greeting = new byte[2];
                    await ReadExactAsync(stream, greeting);
                    var methods = new byte[greeting[1]];
                    await ReadExactAsync(stream, methods);
                    await stream.WriteAsync(new byte[] { 5, 0 });

                    var header = new byte[3];
                    await ReadExactAsync(stream, header);
                    var target = await Socks5Address.ReadAsync(stream, _cts.Token);
                    Interlocked.Increment(ref _requests);

                    if (header[1] == Socks5.CmdUdpAssociate)
                    {
                        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                        var bound = (IPEndPoint)udp.Client.LocalEndPoint!;
                        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1,
                            (byte)(bound.Port >> 8), (byte)bound.Port });
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                while (!_cts.IsCancellationRequested)
                                {
                                    var datagram = await udp.ReceiveAsync(_cts.Token);
                                    if (!UdpSocks.TryParse(datagram.Buffer, out var udpTarget,
                                            out var headerLength, out _))
                                        continue;
                                    using var remoteUdp = new UdpClient(udpTarget.Address?.AddressFamily
                                                                        ?? AddressFamily.InterNetwork);
                                    var payload = datagram.Buffer.AsMemory(headerLength);
                                    await remoteUdp.SendAsync(payload,
                                        new IPEndPoint(udpTarget.Address ?? IPAddress.Loopback, udpTarget.Port),
                                        _cts.Token);
                                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                                    var answer = await remoteUdp.ReceiveAsync(timeout.Token);
                                    var wrapped = UdpSocks.Build(answer.Buffer, answer.RemoteEndPoint);
                                    await udp.SendAsync(wrapped, wrapped.Length, datagram.RemoteEndPoint);
                                }
                            }
                            catch { /* closed */ }
                        }, CancellationToken.None);
                        var discard = new byte[128];
                        while (!_cts.IsCancellationRequested)
                        {
                            var read = await stream.ReadAsync(discard, _cts.Token);
                            if (read == 0) break;
                        }
                        return;
                    }

                    using var remote = new TcpClient();
                    await remote.ConnectAsync(target.Host, target.Port, _cts.Token);
                    await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
                    var remoteStream = remote.GetStream();
                    var t1 = Copy(stream, remoteStream, _cts.Token);
                    var t2 = Copy(remoteStream, stream, _cts.Token);
                    await Task.WhenAny(t1, t2);
                    try { remote.Close(); } catch { /* ignore */ }
                }
                catch { /* closed */ }
            }
        }

        private static async Task Copy(Stream from, Stream to, CancellationToken ct)
        {
            var buffer = new byte[8192];
            try
            {
                while (true)
                {
                    var read = await from.ReadAsync(buffer, ct);
                    if (read == 0) break;
                    await to.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            catch { /* closed */ }
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
