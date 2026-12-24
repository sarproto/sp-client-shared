using System.Net;
using System.Net.Sockets;

namespace Saturn.Routing;

/// <summary>Minimal SOCKS5 client used to reach the official engine's local listener.</summary>
public static class UpstreamSocksClient
{
    public static async Task<TcpClient> ConnectAsync(string proxyHost, int proxyPort, Socks5Address target,
        CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await client.ConnectAsync(proxyHost, proxyPort, timeout.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { Socks5.Version, 0x01, 0x00 }, timeout.Token).ConfigureAwait(false);
            var method = await Socks5Address.ReadExactAsync(stream, 2, timeout.Token).ConfigureAwait(false);
            if (method[0] != Socks5.Version || method[1] != 0x00)
                throw new Socks5Exception("The local SOCKS engine rejected authentication");

            var request = BuildConnectRequest(target);
            await stream.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            var reply = await Socks5Address.ReadExactAsync(stream, 3, timeout.Token).ConfigureAwait(false);
            if (reply[0] != Socks5.Version) throw new Socks5Exception("Invalid response from the SOCKS engine");
            if (reply[1] != Socks5.ReplySucceeded)
                throw new Socks5Exception($"The engine did not open the connection (code {reply[1]})");
            await Socks5Address.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static async Task<(IPEndPoint Relay, TcpClient Control)> AssociateUdpWithControlAsync(
        string proxyHost, int proxyPort, CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await client.ConnectAsync(proxyHost, proxyPort, timeout.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(new byte[] { Socks5.Version, 0x01, 0x00 }, timeout.Token).ConfigureAwait(false);
            var method = await Socks5Address.ReadExactAsync(stream, 2, timeout.Token).ConfigureAwait(false);
            if (method[1] != 0x00) throw new Socks5Exception("The local SOCKS engine rejected the UDP association");
            await stream.WriteAsync(new byte[] { Socks5.Version, Socks5.CmdUdpAssociate, 0x00, 0x01, 0, 0, 0, 0, 0, 0 },
                timeout.Token).ConfigureAwait(false);
            var reply = await Socks5Address.ReadExactAsync(stream, 3, timeout.Token).ConfigureAwait(false);
            if (reply[1] != Socks5.ReplySucceeded)
                throw new Socks5Exception($"The engine did not open the UDP association (code {reply[1]})");
            var bound = await Socks5Address.ReadAsync(stream, timeout.Token).ConfigureAwait(false);

            var address = bound.Address ?? IPAddress.Loopback;
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) address = IPAddress.Loopback;
            return (new IPEndPoint(address, bound.Port), client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static async Task<IPEndPoint> AssociateUdpAsync(string proxyHost, int proxyPort,
        CancellationToken cancellationToken)
    {
        var (relay, client) = await AssociateUdpWithControlAsync(proxyHost, proxyPort, cancellationToken)
            .ConfigureAwait(false);
        var stream = client.GetStream();
        _ = Task.Run(async () =>
        {
            try
            {
                var buffer = new byte[1];
                while (await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0) { }
            }
            catch { /* ignore */ }
            finally { client.Dispose(); }
        }, CancellationToken.None);
        return relay;
    }

    private static byte[] BuildConnectRequest(Socks5Address target)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(Socks5.Version);
        ms.WriteByte(Socks5.CmdConnect);
        ms.WriteByte(0x00);
        if (target.Address == null)
        {
            var host = System.Text.Encoding.UTF8.GetBytes(target.Host);
            if (host.Length > 255) throw new Socks5Exception("Domain name is too long");
            ms.WriteByte(0x03);
            ms.WriteByte((byte)host.Length);
            ms.Write(host);
        }
        else
        {
            ms.WriteByte(target.Address.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01);
            ms.Write(target.Address.GetAddressBytes());
        }
        ms.WriteByte((byte)(target.Port >> 8));
        ms.WriteByte((byte)target.Port);
        return ms.ToArray();
    }
}
