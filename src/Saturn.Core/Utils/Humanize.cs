using System.Globalization;

namespace Saturn.Core.Utils;

public static class Humanize
{
    public static string Bytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{(int)value} {units[unit]}"
            : value.ToString(value >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    public static string Speed(double bytesPerSecond) => Bytes((long)Math.Max(0, bytesPerSecond)) + "/s";

    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        return $"{span.Minutes:00}:{span.Seconds:00}";
    }

    public static string Relative(DateTimeOffset when)
    {
        var delta = DateTimeOffset.Now - when;
        if (delta.TotalMinutes < 1) return "just now";
        if (delta.TotalHours < 1) return $"{(int)delta.TotalMinutes} min ago";
        if (delta.TotalDays < 1) return $"{(int)delta.TotalHours} h ago";
        if (delta.TotalDays < 30) return $"{(int)delta.TotalDays} d ago";
        return when.ToString("dd.MM.yyyy", CultureInfo.CurrentCulture);
    }

    public static string Plural(int count, string one, string few, string many)
    {
        var mod100 = Math.Abs(count) % 100;
        var mod10 = Math.Abs(count) % 10;
        if (mod100 is >= 11 and <= 14) return many;
        return mod10 switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many,
        };
    }

    public static string PingQuality(int pingMs) => pingMs switch
    {
        <= 0 => "unknown",
        <= 90 => "good",
        <= 220 => "ok",
        _ => "slow",
    };

    public static string PingLabel(int pingMs) => pingMs switch
    {
        <= 0 => "—",
        <= 90 => "Fast",
        <= 220 => "OK",
        _ => "Slow",
    };

    /// <summary>Turns technical connection errors into calm, easy-to-read guidance.</summary>
    public static string FriendlyError(string? rawError)
    {
        if (string.IsNullOrWhiteSpace(rawError))
            return "Something went wrong. Tap Try Again or pick another server.";
        var lower = rawError.ToLowerInvariant();
        if (lower.Contains("timeout") || lower.Contains("timed out") || lower.Contains("did not confirm"))
            return "The server didn't answer in time. Check your internet or try another server.";
        if (lower.Contains("refused") || lower.Contains("unreachable") || lower.Contains("no such host") || lower.Contains("dns"))
            return "Couldn't reach this server. Check your internet or pick a different location.";
        if (lower.Contains("unknowndevice") || lower.Contains("not enrolled"))
            return "This device key is not registered on the server. Add your public key in the panel.";
        if (lower.Contains("badsignature"))
            return "The device key signature was rejected. Check that your private key matches the registered public key.";
        if (lower.Contains("quotaexceeded") || lower.Contains("quota"))
            return "Your traffic quota or concurrent session limit has been reached.";
        if (lower.Contains("expired"))
            return "This device access or clock timestamp has expired.";
        if (lower.Contains("policydenied") || lower.Contains("disabled"))
            return "This device is currently disabled by the server policy.";
        if (lower.Contains("auth") || lower.Contains("401") || lower.Contains("403") || lower.Contains("unauthorized"))
            return "The server didn't accept the device key. Please check your server link.";
        if (lower.Contains("cert") || lower.Contains("tls") || lower.Contains("ssl") || lower.Contains("handshake"))
            return "Couldn't verify the server's safety lock. Ask for a fresh link or try another server.";
        if (lower.Contains("port") && (lower.Contains("use") || lower.Contains("busy") || lower.Contains("bind")))
            return "Another app is using the local port. Close it or change the port in Settings.";
        if (lower.Contains("admin") || lower.Contains("elevat") || lower.Contains("privilege"))
            return "Whole Device mode needs permission. Try Apps & Web mode instead.";
        return rawError.Length > 140 ? rawError[..137].TrimEnd() + "…" : rawError;
    }
}
