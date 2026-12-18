namespace VpnClient.Service.System;

/// <summary>
/// Persists the runtime health supervision switch so an explicit user choice survives service
/// restarts. When the file is absent the service falls back to appsettings/environment config.
/// </summary>
public static class RuntimeHealthStateStore
{
    public static string DefaultPath
    {
        get
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var root = string.IsNullOrEmpty(programData) ? AppContext.BaseDirectory : programData;
            return Path.Combine(root, "VpnClient", "runtime-health-enabled");
        }
    }

    public static bool ReadEnabled(bool fallback, string? path = null)
    {
        try
        {
            var target = path ?? DefaultPath;
            if (!File.Exists(target))
            {
                return fallback;
            }

            var value = File.ReadAllText(target).Trim();
            if (value.Equals("1", StringComparison.OrdinalIgnoreCase)
                || value.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (value.Equals("0", StringComparison.OrdinalIgnoreCase)
                || value.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return fallback;
        }
    }

    public static void WriteEnabled(bool enabled, string? path = null)
    {
        var target = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = target + ".tmp";
        File.WriteAllText(temporary, enabled ? "1" : "0");
        File.Move(temporary, target, overwrite: true);
    }
}
