using System.Runtime.Versioning;
using Microsoft.Win32;

namespace VpnClient.UI.Services;

public interface IAutostartService
{
    bool IsEnabled();

    void SetEnabled(bool enabled);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsAutostartService : IAutostartService
{
    public const string ValueName = "VpnClient";
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string MinimizedArgument = "--minimized";

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Cannot open current-user Windows Run key.");

        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            executablePath = Path.Combine(AppContext.BaseDirectory, "FrenchmansVpn.exe");
        }

        key.SetValue(ValueName, BuildStartupCommand(executablePath));
    }

    public static string BuildStartupCommand(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var fullPath = Path.GetFullPath(executablePath.Trim().Trim('"'));
        return "\"" + fullPath.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"" + " " + MinimizedArgument;
    }
}
