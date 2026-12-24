using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Saturn.Core.Models;
using Saturn.Core.Routing;
using Saturn.Core.Utils;

namespace Saturn.Routing;

public sealed partial class SocksRouter
{
    private async Task HandleUdpAssociateAsync(TcpClient control, Socks5Address requested, string? process,
        CancellationToken cancellationToken)
    {
        var stream = control.GetStream();
        var controlEp = (IPEndPoint?)control.Client.RemoteEndPoint;
        var local = (IPEndPoint?)control.Client.LocalEndPoint;
        var bindAddress = local?.Address ?? IPAddress.Loopback;
        if (bindAddress.Equals(IPAddress.Any) || bindAddress.Equals(IPAddress.IPv6Any)) bindAddress = IPAddress.Loopback;

        using var udp = new UdpClient(new IPEndPoint(bindAddress, 0));
        var relayEp = (IPEndPoint)udp.Client.LocalEndPoint!;
        await Socks5.WriteReplyAsync(stream, Socks5.ReplySucceeded, relayEp.Address, relayEp.Port, cancellationToken)
            .ConfigureAwait(false);

        IPEndPoint? clientUdpEp = null;
        var requestedPort = requested.Port;
        void SendToClient(byte[] data)
        {
            var endpoint = clientUdpEp;
            if (endpoint == null) return;
            try
            {
                udp.Send(data, data.Length, endpoint);
                _stats.AddDown(data.Length);
            }
            catch { /* client gone */ }
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        UpstreamUdpAssociation? upstream = null;
        async Task<UpstreamUdpAssociation> GetUpstreamAsync()
        {
            if (upstream != null) return upstream;
            upstream = await UpstreamUdpAssociation.CreateAsync(_options.UpstreamHost,
                _options.UpstreamPort, SendToClient, linked.Token).ConfigureAwait(false);
            return upstream;
        }
        var directChannels = new ConcurrentDictionary<string, DirectUdpChannel>(StringComparer.OrdinalIgnoreCase);
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task ReceiveLoop()
        {
            while (!linked.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try
                {
                    result = await udp.ReceiveAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { continue; }

                if (controlEp != null && !result.RemoteEndPoint.Address.Equals(controlEp.Address))
                    continue;
                if (requestedPort != 0 && result.RemoteEndPoint.Port != requestedPort)
                    continue;
                clientUdpEp ??= result.RemoteEndPoint;
                if (!result.RemoteEndPoint.Equals(clientUdpEp))
                    continue;
                if (!UdpSocks.TryParse(result.Buffer, out var target, out var headerLength, out var fragment))
                    continue;
                if (fragment != 0) continue;
                var payload = result.Buffer.AsMemory(headerLength);

                var context = new RoutingContext
                {
                    Host = target.Host,
                    Address = target.Address,
                    Port = target.Port,
                    ProcessName = process,
                    Protocol = RuleProtocol.Udp,
                };
                var decision = Decide(context);
                var ruleName = decision.Rule == null ? decision.Reason : decision.Rule.Name;
                var key = target.Authority;
                if (reported.Add(key))
                {
                    if (decision.IsBlocked) _stats.CountBlocked();
                    else if (decision.Action == RuleAction.Proxy) _stats.CountProxy();
                    else _stats.CountDirect();
                    Report(key, decision.IsBlocked ? "block" : decision.Action == RuleAction.Proxy ? "proxy" : "direct",
                        ruleName, process, true, 0, 0);
                }
                if (decision.IsBlocked) continue;
                if (context.Port is 0 or > 65535) continue;

                if (decision.Action == RuleAction.Proxy)
                {
                    try
                    {
                        _stats.AddUp(result.Buffer.Length);
                        var association = await GetUpstreamAsync().ConfigureAwait(false);
                        await association.SendAsync(result.Buffer, linked.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Debug("router", "UDP via VPN: " + ex.Message);
                    }
                    continue;
                }

                // Direct: resolve once (async) and keep a channel per destination, evicting idle ones.
                try
                {
                    if (!directChannels.TryGetValue(key, out var channel))
                    {
                        var created = await DirectUdpChannel.CreateAsync(target, SendToClient, linked.Token)
                            .ConfigureAwait(false);
                        if (created == null) continue;
                        if (directChannels.TryAdd(key, created))
                        {
                            channel = created;
                            // Bound channel count by evicting stale entries.
                            if (directChannels.Count > 256)
                            {
                                var cutoff = DateTimeOffset.UtcNow.AddMinutes(-2);
                                foreach (var kv in directChannels)
                                {
                                    if (kv.Value.LastUsed < cutoff && directChannels.TryRemove(kv.Key, out var evicted))
                                        _ = evicted.DisposeAsync();
                                }
                            }
                        }
                        else
                        {
                            await created.DisposeAsync().ConfigureAwait(false);
                            channel = directChannels[key];
                        }
                    }
                    _stats.AddUp(payload.Length);
                    await channel.SendAsync(payload, linked.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppLog.Debug("router", $"UDP direct {key}: {ex.Message}");
                }
            }
        }

        async Task ControlWatch()
        {
            var buffer = new byte[256];
            try
            {
                while (!linked.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
                    if (read == 0) break;
                }
            }
            catch { /* closed */ }
            finally
            {
                try { linked.Cancel(); } catch { /* ignore */ }
            }
        }

        var receiveTask = ReceiveLoop();
        var watchTask = ControlWatch();
        await Task.WhenAny(receiveTask, watchTask).ConfigureAwait(false);
        try { linked.Cancel(); } catch { /* ignore */ }
        foreach (var channel in directChannels.Values)
        {
            try { await channel.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }
        if (upstream != null)
        {
            try { await upstream.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }
        try { await Task.WhenAll(receiveTask, watchTask).ConfigureAwait(false); } catch { /* ignore */ }
    }

    private sealed class DirectUdpChannel : IAsyncDisposable
    {
        private readonly UdpClient _udp;
        private readonly IPEndPoint _target;
        private readonly Action<byte[]> _onResponse;
        private readonly CancellationTokenSource _cts;
        public DateTimeOffset LastUsed { get; private set; } = DateTimeOffset.UtcNow;

        private DirectUdpChannel(IPAddress address, int port, Action<byte[]> onResponse, CancellationToken cancellation)
        {
            _onResponse = onResponse;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            _target = new IPEndPoint(address, port);
            _udp = new UdpClient(address.AddressFamily);
            _udp.Client.Bind(new IPEndPoint(address.AddressFamily == AddressFamily.InterNetworkV6
                ? IPAddress.IPv6Any
                : IPAddress.Any, 0));
            _ = Task.Run(ReceiveLoop, CancellationToken.None);
        }

        public static async Task<DirectUdpChannel?> CreateAsync(Socks5Address target, Action<byte[]> onResponse,
            CancellationToken cancellation)
        {
            var address = target.Address;
            if (address == null)
            {
                var resolved = await Dns.GetHostAddressesAsync(target.Host, cancellation).ConfigureAwait(false);
                address = resolved.FirstOrDefault();
                if (address == null) return null;
            }
            return new DirectUdpChannel(address, target.Port, onResponse, cancellation);
        }

        private async Task ReceiveLoop()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var result = await _udp.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                    LastUsed = DateTimeOffset.UtcNow;
                    _onResponse(UdpSocks.Build(result.Buffer, result.RemoteEndPoint));
                }
            }
            catch { /* closed */ }
        }

        public async ValueTask SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
        {
            LastUsed = DateTimeOffset.UtcNow;
            await _udp.SendAsync(payload, _target, cancellationToken).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync()
        {
            try { _cts.Cancel(); } catch { /* ignore */ }
            try { _udp.Dispose(); } catch { /* ignore */ }
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class UpstreamUdpAssociation : IAsyncDisposable
    {
        private readonly UdpClient _udp;
        private readonly TcpClient _control;
        private readonly IPEndPoint _relay;
        private readonly CancellationTokenSource _cts;

        private UpstreamUdpAssociation(IPEndPoint relay, TcpClient control, Action<byte[]> onResponse)
        {
            _relay = relay;
            _control = control;
            _cts = new CancellationTokenSource();
            _udp = new UdpClient(_relay.AddressFamily);
            _udp.Client.Bind(new IPEndPoint(_relay.AddressFamily == AddressFamily.InterNetworkV6
                ? IPAddress.IPv6Any
                : IPAddress.Any, 0));
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        var result = await _udp.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                        onResponse(result.Buffer);
                    }
                }
                catch { /* closed */ }
            }, CancellationToken.None);
        }

        public static async Task<UpstreamUdpAssociation> CreateAsync(string host, int port, Action<byte[]> onResponse,
            CancellationToken cancellationToken)
        {
            var (relay, control) = await UpstreamSocksClient.AssociateUdpWithControlAsync(host, port, cancellationToken)
                .ConfigureAwait(false);
            return new UpstreamUdpAssociation(relay, control, onResponse);
        }

        public async ValueTask SendAsync(byte[] datagram, CancellationToken cancellationToken) =>
            await _udp.SendAsync(datagram, datagram.Length, _relay).ConfigureAwait(false);

        public ValueTask DisposeAsync()
        {
            try { _cts.Cancel(); } catch { /* ignore */ }
            try { _udp.Dispose(); } catch { /* ignore */ }
            try { _control.Dispose(); } catch { /* ignore */ }
            _cts.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

public static class UdpSocks
{
    public static bool TryParse(byte[] datagram, out Socks5Address target, out int headerLength, out byte fragment)
    {
        target = null!;
        headerLength = 0;
        fragment = 0;
        if (datagram.Length < 4) return false;
        if (datagram[0] != 0 || datagram[1] != 0) return false;
        fragment = datagram[2];
        var atyp = datagram[3];
        var offset = 4;
        IPAddress? address = null;
        string host;
        switch (atyp)
        {
            case 0x01:
                if (datagram.Length < offset + 4 + 2) return false;
                address = new IPAddress(datagram.AsSpan(offset, 4));
                host = address.ToString();
                offset += 4;
                break;
            case 0x03:
                if (datagram.Length < offset + 1) return false;
                var length = datagram[offset++];
                if (datagram.Length < offset + length + 2) return false;
                host = Encoding.UTF8.GetString(datagram, offset, length);
                offset += length;
                break;
            case 0x04:
                if (datagram.Length < offset + 16 + 2) return false;
                address = new IPAddress(datagram.AsSpan(offset, 16));
                host = address.ToString();
                offset += 16;
                break;
            default:
                return false;
        }
        var port = BinaryPrimitives.ReadUInt16BigEndian(datagram.AsSpan(offset, 2));
        offset += 2;
        target = new Socks5Address { Atyp = atyp, Host = host, Address = address, Port = port };
        headerLength = offset;
        return true;
    }

    public static byte[] Build(byte[] payload, IPEndPoint source)
    {
        using var ms = new MemoryStream(payload.Length + 22);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.WriteByte(0);
        var address = source.Address.IsIPv4MappedToIPv6 ? source.Address.MapToIPv4() : source.Address;
        ms.WriteByte(address.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01);
        ms.Write(address.GetAddressBytes());
        var port = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(port, (ushort)source.Port);
        ms.Write(port);
        ms.Write(payload);
        return ms.ToArray();
    }
}
