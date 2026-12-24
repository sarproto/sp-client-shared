using System.Numerics;
using System.Text;
using Saturn.Core.Models;

namespace Saturn.Core.DeepLink;

public sealed class DeepLinkException(string message) : Exception(message);

public sealed record DeepLinkResult(EndpointConfig Endpoint, string? Name);

/// <summary>
/// Implements the Saturn <c>saturn://?</c> deep-link format, version 2
/// (https://github.com/TrustTunnel/TrustTunnel/blob/master/DEEP_LINK.md).
/// </summary>
public static class DeepLinkCodec
{
    public const int MaxSupportedVersion = 2;

    private static readonly UTF8Encoding Utf8 = new(false);

    public static bool LooksLikeDeepLink(string? text) =>
        TryStripScheme(text?.TrimStart(), out _);

    private static bool TryStripScheme(string? text, out string payload)
    {
        payload = "";
        if (text == null) return false;
        foreach (var prefix in new[] { "saturn://", "saturn://", "tt://" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                payload = text[prefix.Length..];
                return true;
            }
        }
        return false;
    }

    public static EndpointConfig Decode(string uri) => DecodeResult(uri).Endpoint;

    public static DeepLinkResult DecodeResult(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) throw new DeepLinkException("Empty link");
        uri = uri.Trim();
        if (!TryStripScheme(uri, out var payload))
            throw new DeepLinkException("The link must start with saturn://, saturn://, or tt://");
        if (payload.StartsWith('?')) payload = payload[1..];
        if (payload.Length == 0) throw new DeepLinkException("The link contains no data");

        byte[] data;
        try
        {
            payload = Uri.UnescapeDataString(payload).Replace('+', '-').Replace('/', '_');
            payload = payload.TrimEnd('=');
            var padded = payload + new string('=', (4 - payload.Length % 4) % 4);
            data = Convert.FromBase64String(padded.Replace('-', '+').Replace('_', '/'));
        }
        catch (Exception ex)
        {
            throw new DeepLinkException("Failed to decode Base64url: " + ex.Message);
        }

        if (data.Length > 512 * 1024) throw new DeepLinkException("Data is too large");

        var result = new EndpointConfig();
        var position = 0;
        int? version = null;
        string? hostname = null;
        string? username = null;
        string? password = null;
        string? displayName = null;
        var addresses = new List<string>();
        var certDer = new MemoryStream();

        while (position < data.Length)
        {
            var tag = ReadVarInt(data, ref position);
            var length = ReadVarInt(data, ref position);
            if (length > int.MaxValue || position + (int)length > data.Length)
                throw new DeepLinkException("Corrupted link structure");
            var value = data.AsSpan(position, (int)length);
            position += (int)length;

            switch (tag)
            {
                case 0x00:
                    var ver = ReadVarInt(value);
                    if (ver > int.MaxValue)
                        throw new DeepLinkException($"Link version {ver} is not supported. Please update the application.");
                    version = (int)ver;
                    break;
                case 0x01:
                    hostname = Utf8.GetString(value);
                    break;
                case 0x02:
                    addresses.Add(Utf8.GetString(value));
                    break;
                case 0x03:
                    result.CustomSni = Utf8.GetString(value);
                    break;
                case 0x04:
                    result.HasIpv6 = ReadBool(value);
                    break;
                case 0x05:
                    username = Utf8.GetString(value);
                    break;
                case 0x06:
                    password = Utf8.GetString(value);
                    break;
                case 0x07:
                    result.SkipVerification = ReadBool(value);
                    break;
                case 0x08:
                    certDer.Write(value);
                    break;
                case 0x09:
                    result.UpstreamProtocol = value.Length > 0 && value[0] == 0x02
                        ? UpstreamProtocol.Http3
                        : UpstreamProtocol.Http2;
                    break;
                case 0x0A:
                    result.AntiDpi = ReadBool(value);
                    break;
                case 0x0B:
                    result.ClientRandom = Utf8.GetString(value);
                    break;
                case 0x0C:
                    displayName = Utf8.GetString(value);
                    break;
                case 0x0D:
                    result.DnsUpstreams = ReadStringArray(value);
                    break;
                case 0x0E:
                    result.SubscriptionUrl = Utf8.GetString(value);
                    break;
                case 0x0F:
                    result.ClientRandomAuthKey = Utf8.GetString(value);
                    break;
                case 0x10:
                    try
                    {
                        result.TlsProfile = TlsProfiles.FromDeepLinkNumber(value.Length > 0 ? value[0] : 0);
                    }
                    catch (ArgumentOutOfRangeException ex)
                    {
                        throw new DeepLinkException("Unsupported TLS profile id: " + ex.Message);
                    }
                    break;
                default:
                    // Unknown tags are ignored for forward compatibility.
                    break;
            }
        }

        if (version is > MaxSupportedVersion)
            throw new DeepLinkException($"Link version {version} is not supported. Please update the application.");

        if (!string.IsNullOrWhiteSpace(result.SubscriptionUrl) &&
            !result.SubscriptionUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new DeepLinkException("The subscription URL must start with https://");

        if (string.IsNullOrWhiteSpace(hostname) || string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(password) || addresses.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(result.SubscriptionUrl))
                throw new DeepLinkException("The link is missing required connection parameters");
        }

        result.Hostname = hostname ?? "";
        result.Addresses = addresses;
        result.Username = username ?? "";
        result.Password = password ?? "";
        if (certDer.Length > 0) result.Certificate = DerToPemChain(certDer.ToArray());
        result.NormalizeAddresses();
        return new DeepLinkResult(result, displayName);
    }

    public static string Encode(EndpointConfig endpoint, string? displayName = null)
    {
        using var payload = new MemoryStream();

        var hasStatic = endpoint.HasStaticConnectionParameters;
        var hasV2Fields = !string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl) ||
                          !string.IsNullOrWhiteSpace(endpoint.ClientRandomAuthKey) ||
                          endpoint.TlsProfile != TlsProfile.Chrome;
        var version = (!hasStatic || hasV2Fields) ? 2 : 1;
        WriteField(payload, 0x00, WriteVarInt((ulong)version));

        if (!string.IsNullOrWhiteSpace(endpoint.Hostname))
            WriteField(payload, 0x01, Utf8.GetBytes(endpoint.Hostname));

        foreach (var address in endpoint.Addresses)
            WriteField(payload, 0x02, Utf8.GetBytes(address));

        if (!string.IsNullOrWhiteSpace(endpoint.CustomSni))
            WriteField(payload, 0x03, Utf8.GetBytes(endpoint.CustomSni));

        WriteField(payload, 0x04, [endpoint.HasIpv6 ? (byte)1 : (byte)0]);

        if (hasStatic)
        {
            WriteField(payload, 0x05, Utf8.GetBytes(endpoint.Username));
            WriteField(payload, 0x06, Utf8.GetBytes(endpoint.Password));
        }

        if (endpoint.SkipVerification) WriteField(payload, 0x07, [1]);
        if (!string.IsNullOrWhiteSpace(endpoint.Certificate))
        {
            var der = PemChainToDer(endpoint.Certificate);
            if (der.Length > 0) WriteField(payload, 0x08, der);
        }

        WriteField(payload, 0x09, [(byte)(endpoint.UpstreamProtocol == UpstreamProtocol.Http3 ? 2 : 1)]);
        if (endpoint.AntiDpi) WriteField(payload, 0x0A, [1]);
        if (!string.IsNullOrWhiteSpace(endpoint.ClientRandom))
            WriteField(payload, 0x0B, Utf8.GetBytes(endpoint.ClientRandom));
        if (!string.IsNullOrWhiteSpace(displayName))
            WriteField(payload, 0x0C, Utf8.GetBytes(displayName));
        if (endpoint.DnsUpstreams.Count > 0)
            WriteField(payload, 0x0D, WriteStringArray(endpoint.DnsUpstreams));
        if (!string.IsNullOrWhiteSpace(endpoint.SubscriptionUrl))
            WriteField(payload, 0x0E, Utf8.GetBytes(endpoint.SubscriptionUrl));
        if (!string.IsNullOrWhiteSpace(endpoint.ClientRandomAuthKey))
            WriteField(payload, 0x0F, Utf8.GetBytes(endpoint.ClientRandomAuthKey));
        if (endpoint.TlsProfile != TlsProfile.Chrome)
            WriteField(payload, 0x10, [(byte)endpoint.TlsProfile]);

        return "saturn://?" + Convert.ToBase64String(payload.ToArray())
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static void WriteField(Stream stream, int tag, ReadOnlySpan<byte> value)
    {
        WriteVarInt(stream, (ulong)tag);
        WriteVarInt(stream, (ulong)value.Length);
        stream.Write(value);
    }

    private static void WriteVarInt(Stream stream, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        var length = VarIntLength(value);
        for (var i = 0; i < length; i++)
            buffer[i] = (byte)(value >> (8 * (length - 1 - i)));
        var prefix = BitOperations.Log2((uint)length);
        buffer[0] |= (byte)(prefix << 6);
        stream.Write(buffer[..length]);
    }

    private static byte[] WriteVarInt(ulong value)
    {
        using var ms = new MemoryStream();
        WriteVarInt(ms, value);
        return ms.ToArray();
    }

    private static int VarIntLength(ulong value) => value switch
    {
        < 1UL << 6 => 1,
        < 1UL << 14 => 2,
        < 1UL << 30 => 4,
        _ => 8,
    };

    private static ulong ReadVarInt(ReadOnlySpan<byte> data, ref int position)
    {
        if (position >= data.Length) throw new DeepLinkException("Unexpected end of data");
        var first = data[position++];
        var length = 1 << (first >> 6);
        if (position + length - 1 > data.Length) throw new DeepLinkException("Corrupted varint");
        ulong value = (ulong)(first & 0x3F);
        for (var i = 1; i < length; i++) value = (value << 8) | data[position++];
        return value;
    }

    private static ulong ReadVarInt(ReadOnlySpan<byte> data)
    {
        var position = 0;
        return ReadVarInt(data, ref position);
    }

    private static bool ReadBool(ReadOnlySpan<byte> value) => value.Length > 0 && value[0] != 0;

    private static List<string> ReadStringArray(ReadOnlySpan<byte> value)
    {
        var result = new List<string>();
        var position = 0;
        while (position < value.Length)
        {
            var rawLength = ReadVarInt(value, ref position);
            if (rawLength > int.MaxValue || position + (int)rawLength > value.Length)
                throw new DeepLinkException("Corrupted string list");
            var length = (int)rawLength;
            result.Add(Utf8.GetString(value.Slice(position, length)));
            position += length;
        }
        return result;
    }

    private static byte[] WriteStringArray(IEnumerable<string> values)
    {
        using var ms = new MemoryStream();
        foreach (var value in values)
        {
            var bytes = Utf8.GetBytes(value);
            WriteVarInt(ms, (ulong)bytes.Length);
            ms.Write(bytes);
        }
        return ms.ToArray();
    }

    private static string DerToPemChain(byte[] der)
    {
        var builder = new StringBuilder();
        var offset = 0;
        while (offset < der.Length)
        {
            var length = ReadDerElementLength(der, offset, out var headerLength);
            if (length <= 0 || headerLength <= 0 || length > der.Length - offset - headerLength)
            {
                builder.AppendLine("-----BEGIN CERTIFICATE-----");
                builder.AppendLine(Convert.ToBase64String(der[offset..], Base64FormattingOptions.InsertLineBreaks));
                builder.AppendLine("-----END CERTIFICATE-----");
                break;
            }
            var cert = der.AsSpan(offset, headerLength + length);
            builder.AppendLine("-----BEGIN CERTIFICATE-----");
            builder.AppendLine(Convert.ToBase64String(cert.ToArray(), Base64FormattingOptions.InsertLineBreaks));
            builder.AppendLine("-----END CERTIFICATE-----");
            offset += headerLength + length;
        }
        return builder.ToString().TrimEnd();
    }

    private static int ReadDerElementLength(byte[] data, int offset, out int headerLength)
    {
        headerLength = 0;
        if (offset + 2 > data.Length || data[offset] != 0x30) return -1;
        var first = data[offset + 1];
        if ((first & 0x80) == 0)
        {
            headerLength = 2;
            return first;
        }
        var count = first & 0x7F;
        if (count is 0 or > 4 || offset + 2 + count > data.Length) return -1;
        var length = 0;
        for (var i = 0; i < count; i++) length = (length << 8) | data[offset + 2 + i];
        headerLength = 2 + count;
        return length;
    }

    private static byte[] PemChainToDer(string pem)
    {
        using var ms = new MemoryStream();
        var lines = pem.Replace("\r", "").Split('\n');
        var inside = false;
        var base64 = new StringBuilder();
        foreach (var line in lines)
        {
            if (line.Contains("BEGIN CERTIFICATE", StringComparison.OrdinalIgnoreCase))
            {
                inside = true;
                base64.Clear();
                continue;
            }
            if (line.Contains("END CERTIFICATE", StringComparison.OrdinalIgnoreCase))
            {
                if (inside)
                {
                    try { ms.Write(Convert.FromBase64String(base64.ToString())); } catch { /* skip malformed */ }
                }
                inside = false;
                continue;
            }
            if (inside) base64.Append(line.Trim());
        }
        return ms.ToArray();
    }
}
