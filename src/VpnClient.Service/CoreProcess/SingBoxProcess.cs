using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VpnClient.Core.Security;

namespace VpnClient.Service.CoreProcess;

public sealed record SingBoxOptions
{
    public required string ExecutablePath { get; init; }

    public required string WorkingDirectory { get; init; }

    public required string RuntimeDirectory { get; init; }

    public TimeSpan CheckTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public bool RequireWintun { get; init; } = true;

    public string? RequiredSha256 { get; init; }
}

public sealed record SingBoxCheckResult(bool Success, string SanitizedOutput, int? ExitCode, string? Error);

public sealed partial class SingBoxProcess : IAsyncDisposable
{
    private readonly SingBoxOptions _options;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly ConcurrentQueue<string> _recentLogs = new();
    private readonly string _configPath;
    private Process? _process;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private string? _lastCheckSanitizedOutput;

    public SingBoxProcess(SingBoxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _configPath = Path.Combine(options.RuntimeDirectory, "sing-box-runtime.json");
    }

    public event Action<string>? CoreLog;

    public event Action? Exited;

    public bool IsRunning => _process is { HasExited: false };

    public int? ProcessId => _process?.Id;

    public string ExecutablePath => _options.ExecutablePath;

    public string? LastCheckSanitizedOutput => _lastCheckSanitizedOutput;

    public IReadOnlyList<string> GetRecentLogs(int limit = 200)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return _recentLogs.TakeLast(limit).ToList();
    }

    public async Task<SingBoxCheckResult> CheckConfigurationAsync(string configJson, CancellationToken cancellationToken = default)
    {
        ValidatePrerequisites(includeWintun: false);
        ValidateJson(configJson);
        Directory.CreateDirectory(_options.RuntimeDirectory);
        var checkPath = Path.Combine(_options.RuntimeDirectory, $"check-{Guid.NewGuid():N}.json");
        try
        {
            await WriteAtomicAsync(checkPath, configJson, cancellationToken).ConfigureAwait(false);
            var result = await RunToCompletionAsync(
                _options.ExecutablePath,
                ["check", "-c", checkPath, "-D", _options.WorkingDirectory],
                _options.CheckTimeout,
                cancellationToken).ConfigureAwait(false);
            var output = SanitizeOutput(result.Output);
            _lastCheckSanitizedOutput = output;
            return new SingBoxCheckResult(result.ExitCode == 0, output, result.ExitCode, result.Error);
        }
        finally
        {
            TryDelete(checkPath);
        }
    }

    public async Task StartAsync(string configJson, bool requireWintun = true, CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
            {
                throw new InvalidOperationException("sing-box is already running.");
            }

            ValidatePrerequisites(includeWintun: _options.RequireWintun && requireWintun);
            ValidateJson(configJson);
            Directory.CreateDirectory(_options.RuntimeDirectory);
            Directory.CreateDirectory(_options.WorkingDirectory);

            var check = await CheckConfigurationAsync(configJson, cancellationToken).ConfigureAwait(false);
            if (!check.Success)
            {
                if (!string.IsNullOrWhiteSpace(check.Error))
                {
                    throw new TimeoutException("sing-box configuration check timed out.");
                }

                var detail = CleanDiagnosticText(check.SanitizedOutput);
                throw new InvalidOperationException(detail.Length == 0
                    ? "sing-box rejected generated configuration."
                    : "sing-box rejected generated configuration: " + detail);
            }

            var temporaryPath = _configPath + ".tmp";
            await WriteAtomicAsync(temporaryPath, configJson, cancellationToken).ConfigureAwait(false);
            if (File.Exists(_configPath))
            {
                File.Delete(_configPath);
            }

            File.Move(temporaryPath, _configPath);

            var startInfo = CreateStartInfo(_options.ExecutablePath, ["run", "-c", _configPath, "-D", _options.WorkingDirectory]);
            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.Exited += (_, _) => Exited?.Invoke();
            if (!process.Start())
            {
                process.Dispose();
                TryDelete(_configPath);
                throw new InvalidOperationException("sing-box failed to start.");
            }

            _process = process;
            _stdoutTask = ReadOutputAsync(process.StandardOutput, cancellationToken);
            _stderrTask = ReadOutputAsync(process.StandardError, cancellationToken);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// Removes stale runtime config/check/probe files left by interrupted tunnel sessions.
    /// Only runs when this core instance is not running; active check probes are protected by age.
    /// </summary>
    public bool CleanupStaleRuntimeFiles()
    {
        if (IsRunning)
        {
            return false;
        }

        var cleaned = false;
        try
        {
            if (Directory.Exists(_options.RuntimeDirectory))
            {
                foreach (var path in Directory.EnumerateFiles(_options.RuntimeDirectory))
                {
                    var name = Path.GetFileName(path);
                    var isRuntimeArtifact = name.Equals("sing-box-runtime.json", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("sing-box-runtime.json.tmp", StringComparison.OrdinalIgnoreCase)
                        || (name.StartsWith("sing-box-runtime.json.", StringComparison.OrdinalIgnoreCase)
                            && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                        || name.StartsWith("check-", StringComparison.OrdinalIgnoreCase);
                    if (!isRuntimeArtifact)
                    {
                        continue;
                    }

                    try
                    {
                        File.Delete(path);
                        cleaned = true;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }

            var probesDirectory = Path.Combine(_options.RuntimeDirectory, "probes");
            if (Directory.Exists(probesDirectory))
            {
                var cutoff = DateTime.UtcNow - TimeSpan.FromHours(1);
                foreach (var directory in Directory.EnumerateDirectories(probesDirectory))
                {
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(directory) >= cutoff)
                        {
                            continue;
                        }

                        Directory.Delete(directory, recursive: true);
                        cleaned = true;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return cleaned;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifecycle.Dispose();
    }

    private async Task StopCoreAsync()
    {
        var process = _process;
        _process = null;
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }
            catch (global::System.ComponentModel.Win32Exception)
            {
                // Process already terminated.
            }

            try
            {
                using var timeout = new CancellationTokenSource(_options.StopTimeout);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Best effort. Process already killed; recovery manager runs.
            }

            var outputTasks = new[] { _stdoutTask, _stderrTask }.Where(static task => task is not null).Cast<Task>().ToArray();
            if (outputTasks.Length > 0)
            {
                try
                {
                    await Task.WhenAll(outputTasks).WaitAsync(_options.StopTimeout).ConfigureAwait(false);
                }
                catch
                {
                    // Output pipe closed during kill.
                }
            }

            _stdoutTask = null;
            _stderrTask = null;
            process.Dispose();
        }

        TryDelete(_configPath);
        TryDelete(_configPath + ".tmp");
    }

    private async Task ReadOutputAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                var sanitized = SanitizeOutput(line);
                if (sanitized.Length == 0)
                {
                    continue;
                }

                _recentLogs.Enqueue(sanitized);
                while (_recentLogs.Count > 1000)
                {
                    _recentLogs.TryDequeue(out _);
                }

                try
                {
                    CoreLog?.Invoke(sanitized);
                }
                catch
                {
                    // Logging must not break core shutdown.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
        catch (IOException)
        {
            // Pipe closed.
        }
    }

    private void ValidatePrerequisites(bool includeWintun)
    {
        if (string.IsNullOrWhiteSpace(_options.ExecutablePath) || !File.Exists(_options.ExecutablePath))
        {
            throw new FileNotFoundException("sing-box.exe was not found.");
        }

        if (_options.RequiredSha256 is { Length: > 0 })
        {
            CoreArtifactVerifier.VerifySha256(_options.ExecutablePath, _options.RequiredSha256);
        }

        if (includeWintun)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(_options.ExecutablePath)) ?? string.Empty;
            var wintun = Directory.GetFiles(directory, "*.dll")
                .Any(static path => Path.GetFileName(path).Equals("wintun.dll", StringComparison.OrdinalIgnoreCase));
            if (!wintun)
            {
                throw new FileNotFoundException("Wintun wintun.dll was not found next to sing-box.exe.");
            }
        }
    }

    private static ProcessStartInfo CreateStartInfo(string executablePath, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath)) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.Clear();
        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";
        var temp = Path.GetTempPath();
        startInfo.Environment["SystemRoot"] = systemRoot;
        startInfo.Environment["WINDIR"] = systemRoot;
        startInfo.Environment["SystemDrive"] = Path.GetPathRoot(systemRoot)?.TrimEnd('\\') ?? "C:";
        startInfo.Environment["TEMP"] = temp;
        startInfo.Environment["TMP"] = temp;
        startInfo.Environment["PATH"] = Path.Combine(systemRoot, "System32") + ";" + systemRoot;
        startInfo.Environment["COMSPEC"] = Path.Combine(systemRoot, "System32", "cmd.exe");
        return startInfo;
    }

    private static async Task<(int ExitCode, string Output, string? Error)> RunToCompletionAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(executablePath, arguments);
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
            var output = (await stdoutTask.ConfigureAwait(false)) + (await stderrTask.ConfigureAwait(false));
            return (process.ExitCode, output, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            KillQuietly(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            KillQuietly(process);
            var output = await CollectOutputSafelyAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            return (-1, output, "sing-box check timed out.");
        }
    }

    private static async Task<string> CollectOutputSafelyAsync(Task<string> stdoutTask, Task<string> stderrTask)
    {
        try
        {
            return (await stdoutTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false))
                + (await stderrTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false));
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temporary, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        File.Move(temporary, path);
    }

    private static void ValidateJson(string configJson)
    {
        try
        {
            using var _ = JsonDocument.Parse(configJson, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Invalid generated sing-box JSON.", nameof(configJson), ex);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static string SanitizeOutput(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sanitized = SensitiveDataSanitizer.Sanitize(value);
        sanitized = SecretJsonRegex().Replace(sanitized, match => match.Groups[1].Value + "***" + match.Groups[2].Value);
        sanitized = SecretAssignmentRegex().Replace(sanitized, match => match.Groups[1].Value + match.Groups[2].Value + "***");
        return sanitized.Length > 4096 ? sanitized[..4096] : sanitized;
    }

    /// <summary>
    /// Produces a single-line, secret-free diagnostic snippet from core output or exception
    /// messages: removes ANSI color sequences, temporary config paths and extra whitespace.
    /// </summary>
    public static string CleanDiagnosticText(string? value, int maxLength = 300)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var cleaned = AnsiEscapeRegex().Replace(value, string.Empty);
        cleaned = SanitizeOutput(cleaned);
        cleaned = ConfigPathPrefixRegex().Replace(cleaned, "decode config: ");
        cleaned = WhitespaceRegex().Replace(cleaned, " ").Trim();
        if (cleaned.Length <= maxLength)
        {
            return cleaned;
        }

        return maxLength == 1 ? "…" : cleaned[..(maxLength - 1)] + "…";
    }

    [GeneratedRegex(@"\x1b\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"(?i)decode config at .*?\.json:\s*")]
    private static partial Regex ConfigPathPrefixRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"(?i)(\x22(?:uuid|id|password|private_key|public_key|short_id|token|secret|pbk|sid|pre_shared_key)\x22\s*:\s*\x22)[^\x22]*(\x22)")]
    private static partial Regex SecretJsonRegex();

    [GeneratedRegex(@"(?i)((?:uuid|id|password|private_key|public_key|short_id|token|secret|pbk|sid|pre_shared_key))(\s*[=:]\s*)\S+")]
    private static partial Regex SecretAssignmentRegex();
}
