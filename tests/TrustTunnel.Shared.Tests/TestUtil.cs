using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace TrustTunnel.Tests;

internal static class TestUtil
{
    public static int FreeTcpPort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static string SelfSignedPem()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=tt-test", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1),
            DateTimeOffset.Now.AddDays(30));
        return certificate.ExportCertificatePem();
    }

    public static string ToBase64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string value)
    {
        var padded = value + new string('=', (4 - value.Length % 4) % 4);
        return Convert.FromBase64String(padded.Replace('-', '+').Replace('_', '/'));
    }

    public static void WriteVarInt(Stream stream, ulong value)
    {
        Span<byte> buffer = stackalloc byte[8];
        var length = value switch
        {
            < 1UL << 6 => 1,
            < 1UL << 14 => 2,
            < 1UL << 30 => 4,
            _ => 8,
        };
        for (var i = 0; i < length; i++) buffer[i] = (byte)(value >> (8 * (length - 1 - i)));
        buffer[0] |= (byte)((length - 1) << 6);
        stream.Write(buffer[..length]);
    }

    public static void WriteField(Stream stream, int tag, ReadOnlySpan<byte> value)
    {
        WriteVarInt(stream, (ulong)tag);
        WriteVarInt(stream, (ulong)value.Length);
        stream.Write(value);
    }
}
