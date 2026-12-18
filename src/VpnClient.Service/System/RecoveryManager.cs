using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using VpnClient.Contracts;

namespace VpnClient.Service.System;

public sealed record RecoveryJournal
{
    public int Version { get; init; } = 1;

    public required string ConnectionId { get; init; }

    public required VpnConnectionMode Mode { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public string? ServerId { get; init; }

    public required string AdapterName { get; init; }

    public bool SingBoxOwnedTunnel { get; init; } = true;

    public int? CoreProcessId { get; init; }

    public string? CoreExecutablePath { get; init; }

    public ProxyApplication? ProxyApplication { get; init; }
}

[SupportedOSPlatform("windows")]
public sealed class RecoveryManager : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _journalPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RecoveryManager(string recoveryDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recoveryDirectory);
        Directory.CreateDirectory(recoveryDirectory);
        _journalPath = Path.Combine(recoveryDirectory, "network-recovery.json");
    }

    public async Task SaveAsync(RecoveryJournal journal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var temporary = _journalPath + ".tmp";
            var json = JsonSerializer.Serialize(journal, JsonOptions);
            await File.WriteAllTextAsync(temporary, json, cancellationToken).ConfigureAwait(false);
            if (File.Exists(_journalPath))
            {
                File.Delete(_journalPath);
            }

            File.Move(temporary, _journalPath);
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool HasPendingJournal => File.Exists(_journalPath) || File.Exists(_journalPath + ".tmp");

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(_journalPath))
            {
                File.Delete(_journalPath);
            }

            if (File.Exists(_journalPath + ".tmp"))
            {
                File.Delete(_journalPath + ".tmp");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecoverAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        RecoveryJournal? journal = null;
        var hasJournalFile = false;
        try
        {
            if (File.Exists(_journalPath))
            {
                hasJournalFile = true;
                var json = await File.ReadAllTextAsync(_journalPath, cancellationToken).ConfigureAwait(false);
                journal = JsonSerializer.Deserialize<RecoveryJournal>(json, JsonOptions);
            }
        }
        catch (JsonException)
        {
            // Corrupt recovery metadata must not prevent service startup; no unsafe network edits are attempted.
        }
        finally
        {
            _gate.Release();
        }

        if (journal is null)
        {
            if (hasJournalFile || File.Exists(_journalPath + ".tmp"))
            {
                try
                {
                    await ClearAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            return;
        }

        // If the service died, stop only the app-recorded sing-box child. Killing sing-box restores
        // routes/DNS it changed and releases Wintun. Never blindly flush routes/DNS or kill another process.
        if (journal.CoreProcessId is { } processId && OperatingSystem.IsWindows())
        {
            await StopRecordedCoreProcessAsync(processId, journal.CoreExecutablePath, cancellationToken).ConfigureAwait(false);
        }

        if (journal.Mode == VpnConnectionMode.SystemProxy && journal.ProxyApplication is not null && OperatingSystem.IsWindows())
        {
            WindowsSystemProxyManager.RestoreConditional(journal.ProxyApplication);
        }

        // Pinned sing-box 1.14.9 Windows test after forced termination with auto_route:
        // routes diff=0, DNS diff=0, app-owned adapter removed. No unsafe `netsh reset`, route flush,
        // DNS reset, or original-state overwrite is performed.
        await ClearAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task StopRecordedCoreProcessAsync(int processId, string? executablePath, CancellationToken cancellationToken)
    {
        if (processId <= 0)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited || !process.ProcessName.Equals("sing-box", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                string? actualPath;
                try
                {
                    actualPath = process.MainModule?.FileName;
                }
                catch (Win32Exception)
                {
                    return; // Cannot verify ownership; fail closed.
                }
                catch (InvalidOperationException)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(actualPath)
                    || !string.Equals(Path.GetFullPath(actualPath), Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase))
                {
                    return; // PID reused or process not created by this app.
                }
            }

            process.Kill(entireProcessTree: true);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // Process already exited.
        }
        catch (InvalidOperationException)
        {
            // Process already exited.
        }
        catch (Win32Exception)
        {
            // Cannot verify/terminate; do not perform unsafe fallbacks.
        }
        catch (UnauthorizedAccessException)
        {
            // Cannot verify/terminate; do not perform unsafe fallbacks.
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Bounded best-effort stop; no unsafe network edits.
        }
    }

    public void Dispose() => _gate.Dispose();
}
