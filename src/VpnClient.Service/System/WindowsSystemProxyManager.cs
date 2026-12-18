using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;

namespace VpnClient.Service.System;

[SupportedOSPlatform("windows")]
public sealed record ProxySnapshot
{
    public int? ProxyEnable { get; init; }

    public string? ProxyServer { get; init; }

    public string? ProxyOverride { get; init; }

    public string? AutoConfigUrl { get; init; }

    public int? AutoDetect { get; init; }
}

[SupportedOSPlatform("windows")]
public sealed record ProxyApplication
{
    public required ProxySnapshot Original { get; init; }

    public required string AppliedProxyServer { get; init; }

    public required string AppliedProxyOverride { get; init; }

    public required int AppliedProxyEnable { get; init; } = 1;

    public required int AppliedAutoDetect { get; init; }

    public required string AppliedAutoConfigUrl { get; init; } = string.Empty;

    public string? TargetUserSid { get; init; }
}

[SupportedOSPlatform("windows")]
public static class WindowsSystemProxyManager
{
    private const string InternetSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const string ProxyEnableName = "ProxyEnable";
    private const string ProxyServerName = "ProxyServer";
    private const string ProxyOverrideName = "ProxyOverride";
    private const string AutoConfigUrlName = "AutoConfigURL";
    private const string AutoDetectName = "AutoDetect";

    public static ProxyApplication ApplyLoopbackProxy(string listenAddress, int port, string? targetUserSid = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(listenAddress);
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        var effectiveTargetUserSid = targetUserSid ?? GetActiveConsoleUserSid() ?? GetCurrentUserSid();
        var original = Capture(effectiveTargetUserSid);
        var endpoint = listenAddress == "::1" ? $"[{listenAddress}]:{port}" : $"{listenAddress}:{port}";
        var appliedProxyServer = $"http={endpoint};https={endpoint}";
        const string appliedProxyOverride = "<local>";

        SetInt(effectiveTargetUserSid, ProxyEnableName, 1);
        SetString(effectiveTargetUserSid, ProxyServerName, appliedProxyServer);
        SetString(effectiveTargetUserSid, ProxyOverrideName, appliedProxyOverride);
        SetString(effectiveTargetUserSid, AutoConfigUrlName, string.Empty);
        SetInt(effectiveTargetUserSid, AutoDetectName, 0);
        Refresh();

        return new ProxyApplication
        {
            Original = original,
            AppliedProxyServer = appliedProxyServer,
            AppliedProxyOverride = appliedProxyOverride,
            AppliedProxyEnable = 1,
            AppliedAutoDetect = 0,
            AppliedAutoConfigUrl = string.Empty,
            TargetUserSid = effectiveTargetUserSid,
        };
    }

    public static ProxySnapshot Capture(string? targetUserSid = null)
    {
        using var key = OpenInternetSettingsKey(targetUserSid, writable: false);
        return new ProxySnapshot
        {
            ProxyEnable = ReadInt(key, ProxyEnableName),
            ProxyServer = ReadString(key, ProxyServerName),
            ProxyOverride = ReadString(key, ProxyOverrideName),
            AutoConfigUrl = ReadString(key, AutoConfigUrlName),
            AutoDetect = ReadInt(key, AutoDetectName),
        };
    }

    public static void RestoreConditional(ProxyApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var targetUserSid = application.TargetUserSid;
        RestoreIntIfUnchanged(targetUserSid, ProxyEnableName, application.AppliedProxyEnable, application.Original.ProxyEnable);
        RestoreStringIfUnchanged(targetUserSid, ProxyServerName, application.AppliedProxyServer, application.Original.ProxyServer);
        RestoreStringIfUnchanged(targetUserSid, ProxyOverrideName, application.AppliedProxyOverride, application.Original.ProxyOverride);
        RestoreStringIfUnchanged(targetUserSid, AutoConfigUrlName, application.AppliedAutoConfigUrl, application.Original.AutoConfigUrl);
        RestoreIntIfUnchanged(targetUserSid, AutoDetectName, application.AppliedAutoDetect, application.Original.AutoDetect);
        Refresh();
    }

    public static bool IsConflictWithExistingProxy(string? targetUserSid = null)
    {
        var current = Capture(targetUserSid);
        return current.ProxyEnable == 1
            || !string.IsNullOrWhiteSpace(current.ProxyServer)
            || !string.IsNullOrWhiteSpace(current.AutoConfigUrl)
            || current.AutoDetect == 1;
    }

    public static string? GetActiveConsoleUserSid()
    {
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == 0xFFFFFFFF || !WTSQueryUserToken(sessionId, out var token) || token == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            using var identity = new WindowsIdentity(token);
            return identity.User?.Value;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static string? GetCurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value;
    }

    private static void RestoreIntIfUnchanged(string? targetUserSid, string name, int appliedValue, int? originalValue)
    {
        using var key = OpenInternetSettingsKey(targetUserSid, writable: true);
        var current = ReadInt(key, name);
        if (current != appliedValue)
        {
            return;
        }

        if (originalValue is null)
        {
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
        else
        {
            key?.SetValue(name, originalValue.Value, RegistryValueKind.DWord);
        }
    }

    private static void RestoreStringIfUnchanged(string? targetUserSid, string name, string appliedValue, string? originalValue)
    {
        using var key = OpenInternetSettingsKey(targetUserSid, writable: true);
        var current = ReadString(key, name);
        if (!string.Equals(current ?? string.Empty, appliedValue, StringComparison.Ordinal))
        {
            return;
        }

        if (originalValue is null)
        {
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
        else
        {
            key?.SetValue(name, originalValue, RegistryValueKind.String);
        }
    }

    private static void SetInt(string? targetUserSid, string name, int value)
    {
        using var key = CreateInternetSettingsKey(targetUserSid);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static void SetString(string? targetUserSid, string name, string value)
    {
        using var key = CreateInternetSettingsKey(targetUserSid);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    private static RegistryKey? OpenInternetSettingsKey(string? targetUserSid, bool writable)
    {
        var root = RegistryRoot(targetUserSid);
        return root.OpenSubKey(KeyPath(targetUserSid), writable);
    }

    private static RegistryKey CreateInternetSettingsKey(string? targetUserSid)
    {
        var root = RegistryRoot(targetUserSid);
        return root.OpenSubKey(KeyPath(targetUserSid), writable: true) ?? root.CreateSubKey(KeyPath(targetUserSid));
    }

    private static RegistryKey RegistryRoot(string? targetUserSid) => string.IsNullOrWhiteSpace(targetUserSid) ? Registry.CurrentUser : Registry.Users;

    private static string KeyPath(string? targetUserSid)
    {
        return string.IsNullOrWhiteSpace(targetUserSid) ? InternetSettingsPath : targetUserSid + @"\" + InternetSettingsPath;
    }

    private static int? ReadInt(RegistryKey? key, string name)
    {
        var value = key?.GetValue(name);
        if (value is null)
        {
            return null;
        }

        return value is int number ? number : int.TryParse(value.ToString(), out var parsed) ? parsed : null;
    }

    private static string? ReadString(RegistryKey? key, string name)
    {
        return key?.GetValue(name)?.ToString();
    }

    private static void Refresh()
    {
        InternetSetOption(IntPtr.Zero, internetOption: 39, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, internetOption: 37, IntPtr.Zero, 0);
        SendNotifyMessage((IntPtr)HwndBroadcast, WmSettingChange, UIntPtr.Zero, "InternetSettings");
    }

    private const int HwndBroadcast = 0xFFFF;
    private const int WmSettingChange = 0x001A;

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOption(IntPtr internet, int internetOption, IntPtr buffer, int bufferLength);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SendNotifyMessage(IntPtr hWnd, int msg, UIntPtr wParam, string lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
