namespace VpnClient.Service.System;

public static class KillSwitchStateStore
{
    public static string DefaultPath
    {
        get
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var root = string.IsNullOrEmpty(programData) ? AppContext.BaseDirectory : programData;
            return Path.Combine(root, "VpnClient", "kill-switch-enabled");
        }
    }

    public static bool ReadEnabled(string? path = null)
    {
        try
        {
            var value = File.ReadAllText(path ?? DefaultPath).Trim();
            return value.Equals("1", StringComparison.OrdinalIgnoreCase)
                || value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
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
