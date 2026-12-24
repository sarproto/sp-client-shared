using System.Numerics;
using System.Security.Cryptography;

namespace Saturn.Core.Crypto;

/// <summary>
/// Pure-C# RFC 8032 Ed25519 key generation and public key derivation (zero external dependencies).
/// Verified against RFC 8032 §7.1 test vectors and Rust <c>ed25519-dalek</c>.
/// </summary>
public static class Ed25519
{
    // Field prime p = 2^255 - 19
    private static readonly BigInteger P = (BigInteger.One << 255) - 19;
    // Curve constant d = -121665/121666 mod p
    private static readonly BigInteger D = Mod((-121665 * ModInv(121666)) % P);
    // Base point B
    private static readonly BigInteger By = Mod(4 * ModInv(5));
    private static readonly BigInteger Bx = RecoverX(By, 0);

    /// <summary>Generates a new random Ed25519 key pair (64-char lowercase hex strings).</summary>
    public static (string PrivateKeyHex, string PublicKeyHex) GenerateKeyPair()
    {
        var seed = new byte[32];
        RandomNumberGenerator.Fill(seed);
        var pub = DerivePublicKey(seed);
        return (Convert.ToHexStringLower(seed), Convert.ToHexStringLower(pub));
    }

    /// <summary>Derives the 32-byte Ed25519 public key hex from a 64-char private key hex seed.</summary>
    public static string DerivePublicKeyHex(string privateKeyHex)
    {
        var seed = DecodeHex32(privateKeyHex);
        return Convert.ToHexStringLower(DerivePublicKey(seed));
    }

    public static byte[] DerivePublicKey(ReadOnlySpan<byte> seed)
    {
        if (seed.Length != 32)
            throw new ArgumentException("Ed25519 private key seed must be 32 bytes.", nameof(seed));
        var h = SHA512.HashData(seed);
        h[0] &= 248;
        h[31] &= 127;
        h[31] |= 64;
        var s = new BigInteger(h.AsSpan(0, 32), isUnsigned: true, isBigEndian: false);
        var pt = ScalarMult(new Point(Bx, By, BigInteger.One, Mod(Bx * By)), s);
        return EncodePoint(pt);
    }

    public static bool IsValidHex32(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var t = hex.Trim();
        return t.Length == 64 && t.All(Uri.IsHexDigit);
    }

    public static byte[] DecodeHex32(string hex)
    {
        var t = (hex ?? "").Trim();
        if (t.Length != 64)
            throw new FormatException("Expected 64 hexadecimal characters (32 bytes).");
        return Convert.FromHexString(t);
    }

    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);

    private static BigInteger Mod(BigInteger a)
    {
        var r = a % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static BigInteger ModInv(BigInteger a) => BigInteger.ModPow(Mod(a), P - 2, P);

    private static BigInteger RecoverX(BigInteger y, int sign)
    {
        var y2 = Mod(y * y);
        var x2 = Mod((y2 - 1) * ModInv(Mod(D * y2 + 1)));
        if (x2.IsZero) return BigInteger.Zero;
        var x = BigInteger.ModPow(x2, (P + 3) / 8, P);
        if (Mod(x * x) != x2)
            x = Mod(x * BigInteger.ModPow(2, (P - 1) / 4, P));
        if ((x.IsEven ? 0 : 1) != sign)
            x = P - x;
        return x;
    }

    private static Point PointAdd(Point p, Point q)
    {
        var a = Mod((p.Y - p.X) * (q.Y - q.X));
        var b = Mod((p.Y + p.X) * (q.Y + q.X));
        var c = Mod(2 * D * p.T * q.T);
        var d = Mod(2 * p.Z * q.Z);
        var e = Mod(b - a);
        var f = Mod(d - c);
        var g = Mod(d + c);
        var h = Mod(b + a);
        return new Point(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    private static Point ScalarMult(Point p, BigInteger k)
    {
        var q = new Point(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);
        var cur = p;
        var e = k;
        while (e > 0)
        {
            if (!e.IsEven) q = PointAdd(q, cur);
            cur = PointAdd(cur, cur);
            e >>= 1;
        }
        return q;
    }

    private static byte[] EncodePoint(Point p)
    {
        var zInv = ModInv(p.Z);
        var x = Mod(p.X * zInv);
        var y = Mod(p.Y * zInv);
        var buf = new byte[32];
        var raw = y.ToByteArray(isUnsigned: true, isBigEndian: false);
        Array.Copy(raw, buf, Math.Min(raw.Length, 32));
        if (!x.IsEven) buf[31] |= 0x80;
        return buf;
    }
}
