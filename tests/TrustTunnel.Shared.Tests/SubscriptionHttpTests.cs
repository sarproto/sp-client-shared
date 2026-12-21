using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using TrustTunnel.Core.Models;
using TrustTunnel.Core.Subscriptions;

namespace TrustTunnel.Tests;

public class SubscriptionHttpTests
{
    [Fact]
    public async Task Fetches_Subscription_Over_Tls_With_Basic_Auth_And_SkipVerification()
    {
        using var cert = CreateCertificate();
        await using var server = new HttpsSubscriptionServer(cert, """{"version":1,"hostname":"localhost","address":"127.0.0.1:8443","username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http3","anti_dpi":false,"skip_verification":true,"name":"TLS Server","dns_upstreams":["1.1.1.1"]}""");
        var url = $"https://user:pass@localhost:{server.Port}/sub";
        var current = new EndpointConfig { Hostname = "localhost", SkipVerification = true };
        var result = await SubscriptionClient.FetchAsync(url, current);
        Assert.Equal("localhost", result.Endpoint.Hostname);
        Assert.Equal("127.0.0.1:8443", Assert.Single(result.Endpoint.Addresses));
        Assert.Equal(UpstreamProtocol.Http3, result.Endpoint.UpstreamProtocol);
        Assert.Equal("TLS Server", result.ServerName);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:pass")),
            server.LastAuthorization);
        Assert.Equal("/sub", server.LastPath);
    }

    [Fact]
    public async Task Uses_Pinned_Certificate_When_Verification_Is_Not_Skipped()
    {
        using var cert = CreateCertificate();
        await using var server = new HttpsSubscriptionServer(cert, """{"version":1,"hostname":"localhost","address":"127.0.0.1:8443","username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http2","anti_dpi":false,"skip_verification":false}""");
        var current = new EndpointConfig { Hostname = "localhost", Certificate = cert.ExportCertificatePem() };
        var result = await SubscriptionClient.FetchAsync($"https://u:p@localhost:{server.Port}/sub", current);
        Assert.Equal("localhost", result.Endpoint.Hostname);
        Assert.Null(result.ServerName);
    }

    [Fact]
    public async Task Rejects_Untrusted_Certificate_By_Default()
    {
        using var cert = CreateCertificate();
        await using var server = new HttpsSubscriptionServer(cert, """{"version":1,"hostname":"localhost","address":"127.0.0.1:8443","username":"u","password":"p","has_ipv6":true,"upstream_protocol":"http2","anti_dpi":false,"skip_verification":false}""");
        var current = new EndpointConfig { Hostname = "localhost" };
        await Assert.ThrowsAsync<SubscriptionException>(() =>
            SubscriptionClient.FetchAsync($"https://u:p@localhost:{server.Port}/sub", current));
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(30));
        // Re-import so the private key is usable by SslStream on all platforms.
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null,
            X509KeyStorageFlags.Exportable);
    }

    private sealed class HttpsSubscriptionServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;
        private readonly string _body;
        private readonly CancellationTokenSource _cts = new();
        private string? _lastAuthorization;
        private string? _lastPath;

        public HttpsSubscriptionServer(X509Certificate2 certificate, string body)
        {
            _certificate = certificate;
            _body = body;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }
        public string? LastAuthorization => Volatile.Read(ref _lastAuthorization);
        public string? LastPath => Volatile.Read(ref _lastPath);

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
                            using var ssl = new SslStream(client.GetStream(), false);
                            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                            {
                                ServerCertificate = _certificate,
                            }, _cts.Token);
                            var header = await ReadHeaderAsync(ssl);
                            var lines = header.Split("\r\n");
                            var requestLine = lines[0].Split(' ');
                            Volatile.Write(ref _lastPath, requestLine.Length > 1 ? requestLine[1] : "");
                            foreach (var line in lines)
                            {
                                if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                                    Volatile.Write(ref _lastAuthorization, line[14..].Trim());
                            }
                            var bodyBytes = Encoding.UTF8.GetBytes(_body);
                            var response = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" +
                                           $"Content-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                            await ssl.WriteAsync(Encoding.ASCII.GetBytes(response), _cts.Token);
                            await ssl.WriteAsync(bodyBytes, _cts.Token);
                        }
                        catch { /* closed */ }
                    }
                });
            }
        }

        private static async Task<string> ReadHeaderAsync(Stream stream)
        {
            var data = new List<byte>();
            var buffer = new byte[1];
            while (data.Count < 64 * 1024)
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0) break;
                data.Add(buffer[0]);
                if (data.Count >= 4 && data[^4] == '\r' && data[^3] == '\n' &&
                    data[^2] == '\r' && data[^1] == '\n')
                    break;
            }
            return Encoding.ASCII.GetString(data.ToArray());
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
