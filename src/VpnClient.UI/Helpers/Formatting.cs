using System.Globalization;

namespace VpnClient.UI.ViewModels;

public static class Formatting
{
    public static string FormatKbps(double? kbps)
    {
        if (kbps is null || kbps < 0 || double.IsNaN(kbps.Value) || double.IsInfinity(kbps.Value))
        {
            return "—";
        }

        var value = kbps.Value;
        if (value >= 1_000_000)
        {
            return $"{value / 1_000_000:0.##} Gbit/s";
        }

        if (value >= 1_000)
        {
            return $"{value / 1_000:0.##} Mbit/s";
        }

        return $"{value:0.#} Kbit/s";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "—";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    public static string FormatDuration(TimeSpan? duration)
    {
        if (duration is null || duration.Value < TimeSpan.Zero)
        {
            return "—";
        }

        var d = duration.Value;
        return d.TotalHours >= 1
            ? d.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : d.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }
}
