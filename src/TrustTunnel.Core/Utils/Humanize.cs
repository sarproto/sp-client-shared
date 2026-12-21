using System.Globalization;

namespace TrustTunnel.Core.Utils;

public static class Humanize
{
    public static string Bytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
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

    public static string Speed(double bytesPerSecond) => Bytes((long)Math.Max(0, bytesPerSecond)) + "/с";

    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        return $"{span.Minutes:00}:{span.Seconds:00}";
    }

    public static string Relative(DateTimeOffset when)
    {
        var delta = DateTimeOffset.Now - when;
        if (delta.TotalMinutes < 1) return "только что";
        if (delta.TotalHours < 1) return $"{(int)delta.TotalMinutes} мин назад";
        if (delta.TotalDays < 1) return $"{(int)delta.TotalHours} ч назад";
        if (delta.TotalDays < 30) return $"{(int)delta.TotalDays} дн назад";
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
}
