using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TrustTunnel.Routing;

public sealed class Socks5Exception(string message) : Exception(message);

public sealed class Socks5Address
{
    public byte Atyp { get; init; }
    public string Host { get; init; } = "";
    public IPAddress? Address { get; init; }
    public int Port { get; init; }

    public string Authority
    {
        get
        {
            if (Address != null)
            {
                return Address.AddressFamily == AddressFamily.InterNetworkV6
                    ? $"[{Address}]:{Port}"
                    : $"{Address}:{Port}";
            }
            return $"{Host}:{Port}";
        }
    }

    public static async Task<Socks5Address> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var atyp = await ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
        IPAddress? address = null;
        string host;
        switch (atyp)
        {
            case 0x01:
            {
                var bytes = await ReadExactAsync(stream, 4, cancellationToken).ConfigureAwait(false);
                address = new IPAddress(bytes);
                host = address.ToString();
                break;
            }
            case 0x03:
            {
                var length = await ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
                if (length == 0) throw new Socks5Exception("Empty domain name");
                var bytes = await ReadExactAsync(stream, length, cancellationToken).ConfigureAwait(false);
                host = Encoding.UTF8.GetString(bytes);
                break;
            }
            case 0x04:
            {
                var bytes = await ReadExactAsync(stream, 16, cancellationToken).ConfigureAwait(false);
                address = new IPAddress(bytes);
                host = address.ToString();
                break;
            }
            default:
                throw new Socks5Exception($"Unsupported address type 0x{atyp:X2}");
        }
        var portBytes = await ReadExactAsync(stream, 2, cancellationToken).ConfigureAwait(false);
        var port = BinaryPrimitives.ReadUInt16BigEndian(portBytes);
        return new Socks5Address { Atyp = atyp, Host = host, Address = address, Port = port };
    }

    public static async Task WriteAsync(Stream stream, IPAddress? address, int port, CancellationToken cancellationToken)
    {
        address ??= IPAddress.Any;
        var atyp = address.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)0x04 : (byte)0x01;
        await stream.WriteAsync(new[] { atyp }, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(address.GetAddressBytes(), cancellationToken).ConfigureAwait(false);
        var portBytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(portBytes, (ushort)port);
        await stream.WriteAsync(portBytes, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<byte> ReadByteAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[1];
        var read = await stream.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
        if (read == 0) throw new Socks5Exception("Connection closed");
        return buffer[0];
    }

    public static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0) throw new Socks5Exception("Connection closed");
            offset += read;
        }
        return buffer;
    }
}

public static class Socks5
{
    public const byte Version = 0x05;
    public const byte CmdConnect = 0x01;
    public const byte CmdBind = 0x02;
    public const byte CmdUdpAssociate = 0x03;

    public const byte ReplySucceeded = 0x00;
    public const byte ReplyGeneralFailure = 0x01;
    public const byte ReplyNotAllowed = 0x02;
    public const byte ReplyNetworkUnreachable = 0x03;
    public const byte ReplyHostUnreachable = 0x04;
    public const byte ReplyConnectionRefused = 0x05;
    public const byte ReplyCommandNotSupported = 0x07;
    public const byte ReplyAddressNotSupported = 0x08;

    public static async Task<byte> NegotiateAsync(Stream stream, string? username, string? password,
        bool requireAuth, CancellationToken cancellationToken, byte? firstByte = null)
    {
        var version = firstByte ?? await Socks5Address.ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
        if (version != Version) throw new Socks5Exception($"Invalid SOCKS version: {version}");
        var methodCount = await Socks5Address.ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
        var methods = await Socks5Address.ReadExactAsync(stream, methodCount, cancellationToken).ConfigureAwait(false);        if (requireAuth)
        {
            if (!methods.Contains((byte)0x02))
            {
                await stream.WriteAsync(new byte[] { Version, 0xFF }, cancellationToken).ConfigureAwait(false);
                throw new Socks5Exception("Client does not support authentication");
            }
            await stream.WriteAsync(new byte[] { Version, 0x02 }, cancellationToken).ConfigureAwait(false);
            var authVersion = await Socks5Address.ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
            if (authVersion != 0x01) throw new Socks5Exception("Invalid authentication version");
            var userLength = await Socks5Address.ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
            var user = Encoding.UTF8.GetString(
                await Socks5Address.ReadExactAsync(stream, userLength, cancellationToken).ConfigureAwait(false));
            var passLength = await Socks5Address.ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
            var pass = Encoding.UTF8.GetString(
                await Socks5Address.ReadExactAsync(stream, passLength, cancellationToken).ConfigureAwait(false));
            var ok = string.Equals(user, username ?? "", StringComparison.Ordinal) &&
                     string.Equals(pass, password ?? "", StringComparison.Ordinal);
            await stream.WriteAsync(new byte[] { 0x01, ok ? (byte)0 : (byte)1 }, cancellationToken)
                .ConfigureAwait(false);
            if (!ok) throw new Socks5Exception("Invalid SOCKS username or password");
            return 0x00;
        }

        if (!methods.Contains((byte)0x00))
        {
            await stream.WriteAsync(new byte[] { Version, 0xFF }, cancellationToken).ConfigureAwait(false);
            throw new Socks5Exception("Client does not support the no-authentication method");
        }
        await stream.WriteAsync(new byte[] { Version, 0x00 }, cancellationToken).ConfigureAwait(false);
        return 0x00;
    }

    public static async Task<(byte Command, Socks5Address Target)> ReadRequestAsync(Stream stream,
        CancellationToken cancellationToken)
    {
        var header = await Socks5Address.ReadExactAsync(stream, 3, cancellationToken).ConfigureAwait(false);
        if (header[0] != Version) throw new Socks5Exception($"Invalid SOCKS version: {header[0]}");
        var target = await Socks5Address.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        return (header[1], target);
    }

    public static async Task WriteReplyAsync(Stream stream, byte reply, IPAddress? boundAddress, int boundPort,
        CancellationToken cancellationToken)
    {
        await stream.WriteAsync(new[] { Version, reply, (byte)0x00 }, cancellationToken).ConfigureAwait(false);
        await Socks5Address.WriteAsync(stream, boundAddress, boundPort, cancellationToken).ConfigureAwait(false);
    }
}
