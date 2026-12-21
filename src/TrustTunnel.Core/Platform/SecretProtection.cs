using System.Text;

namespace TrustTunnel.Core.Platform;

/// <summary>
/// Encrypts secrets (passwords, subscription URLs, router credentials) before they are written to JSON.
/// Desktop implementations: DPAPI on Windows, Keychain on macOS/iOS, Android Keystore on Android.
/// </summary>
public interface ISecretProtector
{
    string Protect(string? value);
    string Unprotect(string? value);
}

/// <summary>
/// Portable compatibility fallback. It only obfuscates values with Base64 and must not be used as
/// the only protection on a real platform. It understands the legacy <c>plain1:</c> format.
/// </summary>
public sealed class Base64SecretProtector : ISecretProtector
{
    public const string Prefix = "plain1:";

    public string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    }

    public string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(value[Prefix.Length..])); }
            catch { return ""; }
        }
        return value;
    }
}
