using System.Globalization;
using System.Text.RegularExpressions;

namespace TrustTunnel.Core.Utils;

public static class DomainUtil
{
    private static readonly IdnMapping Idn = new();

    public static string Normalize(string host)
    {
        host = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0) return "";
        if (host.StartsWith("*.")) host = host[2..];
        try
        {
            if (!host.All(c => c < 128)) host = Idn.GetAscii(host).ToLowerInvariant();
        }
        catch
        {
            // Keep the original value if IDN conversion fails.
        }
        return host;
    }

    public static bool IsDomainLike(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Contains('.') &&
        value.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '*') &&
        !System.Net.IPAddress.TryParse(value, out _);

    public static bool SuffixMatches(string host, string suffix)
    {
        host = Normalize(host);
        suffix = Normalize(suffix);
        if (suffix.Length == 0) return false;
        if (suffix.StartsWith("full:")) return host == Normalize(suffix[5..]);
        return host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal);
    }

    public static bool WildcardMatches(string value, string pattern)
    {
        pattern = pattern.Trim();
        if (pattern.Length == 0) return false;
        if (!pattern.Contains('*') && !pattern.Contains('?'))
            return string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase);
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(200));
    }
}
