using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace VpnClient.Service.Apps;

public sealed record ApplicationInfo
{
    public required string DisplayName { get; init; }

    public required string ProcessName { get; init; }

    public string? ExePath { get; init; }

    public string? IconPath { get; init; }

    public string? Publisher { get; init; }

    public bool IsRunning { get; init; }

    public bool IsInstalled { get; init; }

    public bool IsPackaged { get; init; }

    public string? PackageId { get; init; }

    public string? PackageFamilyName { get; init; }

    public string? PackageFullName { get; init; }

    public string? AppUserModelId { get; init; }

    public string? InstallLocation { get; init; }
}

public interface IApplicationDiscoveryService
{
    Task<IReadOnlyList<ApplicationInfo>> ListRunningApplicationsAsync(string? search = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ApplicationInfo>> ListInstalledApplicationsAsync(string? search = null, CancellationToken cancellationToken = default);

    ApplicationInfo AddManualExecutable(string exePath, string? displayName = null);
}

public sealed class WindowsApplicationDiscoveryService : IApplicationDiscoveryService
{
    public Task<IReadOnlyList<ApplicationInfo>> ListRunningApplicationsAsync(string? search = null, CancellationToken cancellationToken = default)
    {
        var result = new List<ApplicationInfo>();
        foreach (var process in Process.GetProcesses())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var processName = process.ProcessName + ".exe";
                var exePath = TryGetProcessPath(process);
                var displayName = !string.IsNullOrWhiteSpace(process.MainWindowTitle) ? process.MainWindowTitle : process.ProcessName;
                var packaged = exePath?.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) == true;
                var packageFullName = packaged ? TryExtractWindowsAppsPackageFullName(exePath!) : null;
                var app = new ApplicationInfo
                {
                    DisplayName = displayName,
                    ProcessName = processName,
                    ExePath = exePath,
                    IconPath = exePath,
                    IsRunning = true,
                    IsPackaged = packaged,
                    PackageFullName = packageFullName,
                    PackageFamilyName = packageFullName is null ? null : TryGetPackageFamilyName(packageFullName),
                    PackageId = packageFullName?.Split('_')[0],
                    AppUserModelId = null,
                };
                if (Matches(app, search))
                {
                    result.Add(app);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (global::System.ComponentModel.Win32Exception)
            {
            }
            catch (NotSupportedException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        return Task.FromResult<IReadOnlyList<ApplicationInfo>>(Distinct(result));
    }

    public async Task<IReadOnlyList<ApplicationInfo>> ListInstalledApplicationsAsync(string? search = null, CancellationToken cancellationToken = default)
    {
        var result = new List<ApplicationInfo>();
        AddRegistryApplications(result, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        AddRegistryApplications(result, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");
        AddRegistryApplications(result, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", view: RegistryView.Registry32);
        AddRegistryApplications(result, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", view: RegistryView.Registry64);
        AddRegistryApplications(result, Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        AddRegistryApplications(result, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", appPaths: true);
        AddRegistryApplications(result, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", appPaths: true, view: RegistryView.Registry32);
        AddStartMenuShortcuts(result, Environment.SpecialFolder.CommonStartMenu);
        AddStartMenuShortcuts(result, Environment.SpecialFolder.StartMenu);

        result.AddRange(await ListStartAppsAsync(cancellationToken).ConfigureAwait(false));
        var filtered = Distinct(result).Where(app => Matches(app, search)).ToList();
        return filtered;
    }

    public ApplicationInfo AddManualExecutable(string exePath, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var expanded = Environment.ExpandEnvironmentVariables(exePath.Trim().Trim('"'));
        var fullPath = Path.GetFullPath(expanded);
        if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Manual application must be a .exe file.", nameof(exePath));
        }

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Executable was not found.", fullPath);
        }

        return new ApplicationInfo
        {
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(fullPath) : displayName.Trim(),
            ProcessName = Path.GetFileName(fullPath),
            ExePath = fullPath,
            IconPath = fullPath,
            IsInstalled = true,
        };
    }

    private static void AddRegistryApplications(List<ApplicationInfo> result, RegistryKey root, string path, bool appPaths = false, RegistryView view = RegistryView.Default)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(root.Name == "HKEY_LOCAL_MACHINE" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view);
            using var key = baseKey.OpenSubKey(path);
            if (key is null)
            {
                return;
            }

            foreach (var subkeyName in key.GetSubKeyNames())
            {
                try
                {
                    using var subkey = key.OpenSubKey(subkeyName);
                    if (subkey is null)
                    {
                        continue;
                    }

                    if (appPaths)
                    {
                        var appPath = subkey.GetValue(string.Empty)?.ToString()?.Trim().Trim('"');
                        if (string.IsNullOrWhiteSpace(appPath) || !appPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        result.Add(new ApplicationInfo
                        {
                            DisplayName = subkeyName,
                            ProcessName = subkeyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? subkeyName : subkeyName + ".exe",
                            ExePath = appPath,
                            IconPath = appPath,
                            IsInstalled = true,
                        });
                        continue;
                    }

                    var displayName = subkey.GetValue("DisplayName")?.ToString();
                    if (string.IsNullOrWhiteSpace(displayName))
                    {
                        continue;
                    }

                    var displayIcon = subkey.GetValue("DisplayIcon")?.ToString();
                    var installLocation = subkey.GetValue("InstallLocation")?.ToString();
                    var uninstallString = subkey.GetValue("UninstallString")?.ToString();
                    var exePath = ExtractExecutablePath(displayIcon) ?? FindExecutableInDirectory(installLocation) ?? ExtractExecutablePath(uninstallString);
                    result.Add(new ApplicationInfo
                    {
                        DisplayName = displayName.Trim(),
                        ProcessName = exePath is null ? string.Empty : Path.GetFileName(exePath),
                        ExePath = exePath,
                        IconPath = displayIcon ?? exePath,
                        Publisher = subkey.GetValue("Publisher")?.ToString(),
                        InstallLocation = installLocation,
                        IsInstalled = true,
                    });
                }
                catch (global::System.Security.SecurityException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (global::System.Security.SecurityException)
        {
        }
    }

    private static void AddStartMenuShortcuts(List<ApplicationInfo> result, Environment.SpecialFolder folder)
    {
        var root = Environment.GetFolderPath(folder);
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return;
        }

        try
        {
            foreach (var shortcut in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var resolved = ResolveShortcut(shortcut);
                var exePath = resolved.TargetPath;
                if (string.IsNullOrWhiteSpace(exePath) || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                result.Add(new ApplicationInfo
                {
                    DisplayName = Path.GetFileNameWithoutExtension(shortcut),
                    ProcessName = Path.GetFileName(exePath),
                    ExePath = exePath,
                    IconPath = string.IsNullOrWhiteSpace(resolved.IconLocation) ? exePath : resolved.IconLocation,
                    IsInstalled = true,
                });
            }
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (IOException)
        {
        }
    }

    private static (string? TargetPath, string? IconLocation) ResolveShortcut(string shortcutPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return (null, null);
            }

            var shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return (null, null);
            }

            var shortcut = shellType.InvokeMember("CreateShortcut", global::System.Reflection.BindingFlags.InvokeMethod, binder: null, target: shell, args: [shortcutPath], culture: CultureInfo.InvariantCulture);
            if (shortcut is null)
            {
                return (null, null);
            }

            var shortcutType = shortcut.GetType();
            var target = shortcutType.InvokeMember("TargetPath", global::System.Reflection.BindingFlags.GetProperty, null, shortcut, null, CultureInfo.InvariantCulture)?.ToString();
            var icon = shortcutType.InvokeMember("IconLocation", global::System.Reflection.BindingFlags.GetProperty, null, shortcut, null, CultureInfo.InvariantCulture)?.ToString();
            return (target, icon?.Split(',')[0].Trim().Trim('"'));
        }
        catch
        {
            return (null, null);
        }
    }

    private static async Task<IReadOnlyList<ApplicationInfo>> ListStartAppsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add("Get-StartApps | Select-Object -Property Name,AppID | ConvertTo-Json -Depth 2");
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return [];
            }

            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(output))
            {
                return [];
            }

            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            var entries = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : [root];
            var result = new List<ApplicationInfo>();
            foreach (var entry in entries)
            {
                var appId = JsonString(entry, "AppID");
                var name = JsonString(entry, "Name") ?? appId ?? string.Empty;
                if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var packaged = appId.Contains('!');
                result.Add(new ApplicationInfo
                {
                    DisplayName = name,
                    ProcessName = packaged ? string.Empty : appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? appId : Path.GetFileName(appId),
                    ExePath = packaged ? null : appId,
                    AppUserModelId = appId,
                    PackageFamilyName = packaged ? appId.Split('!')[0] : null,
                    PackageId = packaged ? appId.Split('!')[0].Split('_')[0] : null,
                    IsInstalled = true,
                    IsPackaged = packaged,
                });
            }

            return result;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or OperationCanceledException or global::System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }

    private static string? JsonString(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText();
            }
        }

        return null;
    }

    private static string? TryGetProcessPath(Process process)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(process.MainModule?.FileName))
            {
                return process.MainModule.FileName;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or global::System.ComponentModel.Win32Exception or NotSupportedException or UnauthorizedAccessException)
        {
        }

        try
        {
            var buffer = new char[32768];
            var size = buffer.Length;
            var handle = OpenProcess(processQueryLimitedInformation: 0x1000, inheritHandle: false, processId: process.Id);
            if (handle != IntPtr.Zero)
            {
                try
                {
                    return QueryFullProcessImageName(handle, flags: 0, buffer, ref size) ? new string(buffer, 0, size) : null;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static string? ExtractExecutablePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        string candidate;
        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            candidate = endQuote > 1 ? trimmed[1..endQuote] : trimmed.Trim('"');
        }
        else
        {
            var exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            candidate = exeIndex >= 0 ? trimmed[..(exeIndex + 4)] : trimmed.Split(',')[0];
        }

        candidate = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
        if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return candidate;
        }
    }

    private static string? FindExecutableInDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        try
        {
            return Directory.GetFiles(directory, "*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string? TryExtractWindowsAppsPackageFullName(string exePath)
    {
        const string marker = @"\WindowsApps\";
        var markerIndex = exePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return null;
        }

        var remainder = exePath[(markerIndex + marker.Length)..];
        var slash = remainder.IndexOf('\\');
        return slash <= 0 ? null : remainder[..slash];
    }

    private static string? TryGetPackageFamilyName(string packageFullName)
    {
        // Full name: Name_Version_Architecture__PublisherId or Name_Version_Architecture_ResourceId_PublisherId.
        var parts = packageFullName.Split('_');
        if (parts.Length < 2)
        {
            return null;
        }

        var publisherId = parts[^1];
        return packageFullName.StartsWith(parts[0] + "_", StringComparison.OrdinalIgnoreCase) ? parts[0] + "_" + publisherId : null;
    }

    private static bool Matches(ApplicationInfo app, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        var query = search.Trim();
        return app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || app.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (app.ExePath?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || (app.PackageId?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || (app.PackageFamilyName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static List<ApplicationInfo> Distinct(IEnumerable<ApplicationInfo> apps)
    {
        var result = new List<ApplicationInfo>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps.OrderBy(static app => app.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            var key = app.ExePath ?? app.AppUserModelId ?? app.PackageFamilyName ?? app.ProcessName + "|" + app.DisplayName;
            if (!string.IsNullOrWhiteSpace(app.ProcessName) && app.ExePath is not null)
            {
                key = app.ExePath;
            }

            if (keys.Add(key))
            {
                result.Add(app);
            }
        }

        return result;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int processQueryLimitedInformation, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, [Out] char[] exeName, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
