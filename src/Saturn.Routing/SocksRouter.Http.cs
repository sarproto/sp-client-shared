using System.Net;
using System.Net.Sockets;
using System.Text;
using Saturn.Core.Models;
using Saturn.Core.Routing;
using Saturn.Core.Utils;

namespace Saturn.Routing;

public sealed partial class SocksRouter
{
    private sealed record RouteResult(RoutingDecision Decision, string RuleName, TcpClient? Remote,
        string? Error, byte SocksReply);

    private static async Task<byte> ReadFirstByteAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[1];
        var read = await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        if (read == 0) throw new IOException("Connection closed");
        return buffer[0];
    }

    private async Task<RouteResult> OpenRouteAsync(Socks5Address target, string? process, RuleProtocol protocol,
        CancellationToken cancellationToken)
    {
        var context = new RoutingContext
        {
            Host = target.Host,
            Address = target.Address,
            Port = target.Port,
            ProcessName = process,
            Protocol = protocol,
        };
        var decision = Decide(context);
        var ruleName = decision.Rule == null ? decision.Reason : decision.Rule.Name;
        if (decision.IsBlocked)
        {
            _stats.CountBlocked();
            return new RouteResult(decision, ruleName, null, "blocked by rule", Socks5.ReplyNotAllowed);
        }

        try
        {
            TcpClient remote;
            if (decision.Action == RuleAction.Proxy)
            {
                remote = await UpstreamSocksClient.ConnectAsync(_options.UpstreamHost, _options.UpstreamPort,
                    target, cancellationToken).ConfigureAwait(false);
                _stats.CountProxy();
            }
            else
            {
                remote = new TcpClient { NoDelay = true };
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                await remote.ConnectAsync(target.Host, target.Port, connectTimeout.Token).ConfigureAwait(false);
                _stats.CountDirect();
            }
            remote.NoDelay = true;
            return new RouteResult(decision, ruleName, remote, null, Socks5.ReplySucceeded);
        }
        catch (Exception ex) when (ex is SocketException or IOException or Socks5Exception or OperationCanceledException)
        {
            _stats.CountFailed();
            var reply = ex is SocketException socket ? MapSocketError(socket) : Socks5.ReplyGeneralFailure;
            return new RouteResult(decision, ruleName, null, ex.Message, reply);
        }
    }

    private async Task HandleHttpProxyAsync(TcpClient client, byte firstByte, string? process, bool requireAuth,
        CancellationToken cancellationToken)
    {
        var stream = client.GetStream();
        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerTimeout.CancelAfter(TimeSpan.FromSeconds(20));

        byte[] headerBytes;
        byte[] extraBytes;
        try
        {
            (headerBytes, extraBytes) = await ReadHttpHeaderAsync(stream, firstByte, headerTimeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
            return;
        }

        var text = Encoding.Latin1.GetString(headerBytes);
        var lines = text.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return;
        var requestLine = lines[0].Split(' ', 3);
        if (requestLine.Length < 3) return;
        var method = requestLine[0];
        var requestTarget = requestLine[1];
        var version = requestLine[2];
        var headers = new List<KeyValuePair<string, string>>();
        string? hostHeader = null;
        string? proxyAuth = null;
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            headers.Add(new KeyValuePair<string, string>(name, value));
            if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase)) hostHeader = value;
            if (string.Equals(name, "Proxy-Authorization", StringComparison.OrdinalIgnoreCase)) proxyAuth = value;
        }

        if (requireAuth && !AuthorizeHttp(proxyAuth))
        {
            await WriteHttpAsync(stream, "407 Proxy Authentication Required",
                "Proxy-Authenticate: Basic realm=\"Saturn\"\r\n", cancellationToken).ConfigureAwait(false);
            return;
        }

        Socks5Address target;
        string? path = null;
        if (string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseAuthority(requestTarget, 443, out var connectTarget))
            {
                await WriteHttpAsync(stream, "400 Bad Request", "", cancellationToken).ConfigureAwait(false);
                return;
            }
            target = connectTarget;
        }
        else
        {
            if (Uri.TryCreate(requestTarget, UriKind.Absolute, out var absolute))
            {
                var port = absolute.IsDefaultPort ? (absolute.Scheme == "https" ? 443 : 80) : absolute.Port;
                var rawHost = absolute.Host.Trim('[', ']');
                var isIp = IPAddress.TryParse(rawHost, out var parsedIp);
                target = new Socks5Address
                {
                    Atyp = isIp
                        ? (parsedIp!.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01)
                        : (byte)0x03,
                    Address = isIp ? parsedIp : null,
                    Host = isIp ? parsedIp!.ToString() : rawHost,
                    Port = port,
                };
                path = absolute.PathAndQuery;
            }
            else if (!string.IsNullOrWhiteSpace(hostHeader) &&
                     TryParseAuthority(hostHeader, 80, out var hostTarget))
            {
                target = hostTarget;
                path = requestTarget;
            }
            else
            {
                await WriteHttpAsync(stream, "400 Bad Request", "", cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        var route = await OpenRouteAsync(target, process, RuleProtocol.Tcp, cancellationToken).ConfigureAwait(false);
        if (route.Remote == null)
        {
            var status = route.Decision.IsBlocked ? "403 Forbidden" : "502 Bad Gateway";
            await WriteHttpAsync(stream, status, "", cancellationToken).ConfigureAwait(false);
            Report(target.Authority, route.Decision.IsBlocked ? "block" : "error", route.RuleName, process, false,
                0, 0, route.Error);
            return;
        }

        using (route.Remote)
        {
            try
            {
                if (string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 Connection Established\r\nProxy-Agent: Saturn\r\n\r\n"),
                        cancellationToken).ConfigureAwait(false);
                    if (extraBytes.Length > 0)
                    {
                        await route.Remote.GetStream().WriteAsync(extraBytes, cancellationToken).ConfigureAwait(false);
                        _stats.AddUp(extraBytes.Length);
                    }
                }
                else
                {
                    var builder = new StringBuilder();
                    builder.Append(method).Append(' ').Append(path ?? "/").Append(' ').Append(version).Append("\r\n");
                    foreach (var header in headers)
                    {
                        if (header.Key.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                            header.Key.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase))
                            continue;
                        builder.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
                    }
                    builder.Append("Connection: close\r\n\r\n");
                    var requestBytes = Encoding.Latin1.GetBytes(builder.ToString());
                    await route.Remote.GetStream().WriteAsync(requestBytes, cancellationToken).ConfigureAwait(false);
                    if (extraBytes.Length > 0)
                        await route.Remote.GetStream().WriteAsync(extraBytes, cancellationToken).ConfigureAwait(false);
                    _stats.AddUp(requestBytes.Length + extraBytes.Length);
                }

                Report(target.Authority,
                    route.Decision.Action == RuleAction.Proxy ? "proxy" : "direct", route.RuleName, process,
                    false, 0, 0);
                var (up, down) = await RelayAsync(client, route.Remote, cancellationToken,
                    bytes => _stats.AddUp(bytes), bytes => _stats.AddDown(bytes)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
            {
                // client closed
            }
        }
    }

    private bool AuthorizeHttp(string? proxyAuth)
    {
        var username = _options.Username;
        var password = _options.Password;
        if (string.IsNullOrWhiteSpace(username) && string.IsNullOrWhiteSpace(password)) return true;
        if (string.IsNullOrWhiteSpace(proxyAuth)) return false;
        var parts = proxyAuth.Split(' ', 2);
        if (parts.Length != 2 || !parts[0].Equals("Basic", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]));
            var colon = decoded.IndexOf(':');
            if (colon < 0) return false;
            return decoded[..colon] == (username ?? "") && decoded[(colon + 1)..] == (password ?? "");
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(byte[] Header, byte[] Extra)> ReadHttpHeaderAsync(NetworkStream stream,
        byte firstByte, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(firstByte);
        var buffer = new byte[4096];
        while (ms.Length < 64 * 1024)
        {
            var end = FindHeaderEnd(ms);
            if (end >= 0)
            {
                var all = ms.ToArray();
                return (all[..end], all[end..]);
            }
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            ms.Write(buffer, 0, read);
        }
        var data = ms.ToArray();
        return (data, []);
    }

    private static int FindHeaderEnd(MemoryStream stream)
    {
        if (stream.Length < 4) return -1;
        var buffer = stream.GetBuffer();
        var length = (int)stream.Length;
        for (var i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == (byte)'\r' && buffer[i + 1] == (byte)'\n' &&
                buffer[i + 2] == (byte)'\r' && buffer[i + 3] == (byte)'\n')
                return i + 4;
        }
        return -1;
    }

    private static async Task WriteHttpAsync(NetworkStream stream, string status, string extraHeaders,
        CancellationToken cancellationToken)
    {
        var text = $"HTTP/1.1 {status}\r\n{extraHeaders}Content-Length: 0\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), cancellationToken).ConfigureAwait(false);
    }

    private static bool TryParseAuthority(string value, int defaultPort, out Socks5Address address)
    {
        address = null!;
        value = value.Trim();
        if (value.Length == 0) return false;
        // Strip scheme if accidentally supplied, then parse host/port manually so ":80" is never
        // rewritten to defaultPort (e.g., 443) via Uri.IsDefaultPort.
        var schemeIdx = value.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx >= 0) value = value[(schemeIdx + 3)..];
        var slashIdx = value.IndexOfAny(['/', '?', '#']);
        if (slashIdx >= 0) value = value[..slashIdx];

        string hostPart;
        var port = defaultPort;
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close <= 1) return false;
            hostPart = value[1..close];
            if (close + 1 < value.Length)
            {
                if (value[close + 1] != ':' || !int.TryParse(value[(close + 2)..], out port))
                    return false;
            }
        }
        else
        {
            var colon = value.LastIndexOf(':');
            if (colon > 0 && value.IndexOf(':') == colon)
            {
                hostPart = value[..colon];
                if (!int.TryParse(value[(colon + 1)..], out port)) return false;
            }
            else
            {
                hostPart = value;
            }
        }

        if (string.IsNullOrWhiteSpace(hostPart) || port is <= 0 or > 65535) return false;
        if (IPAddress.TryParse(hostPart, out var ip))
        {
            address = new Socks5Address
            {
                Atyp = ip.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01,
                Address = ip,
                Host = ip.ToString(),
                Port = port,
            };
        }
        else
        {
            address = new Socks5Address { Atyp = 0x03, Host = hostPart, Port = port };
        }
        return true;
    }
}
