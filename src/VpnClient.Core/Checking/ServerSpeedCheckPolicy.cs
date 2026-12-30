namespace VpnClient.Core.Checking;

/// <summary>A stored speed sample together with the moment it was actually measured.</summary>
public readonly record struct SpeedSample(double Kbps, DateTimeOffset MeasuredAt);

/// <summary>
/// Decides whether a stored speed sample is recent enough to be reused instead of
/// downloading the speed payload again. Speed measurements are the most expensive
/// part of a quality check, so they are throttled per server for both background
/// automatic checks and interactive L2 checks.
/// </summary>
public static class ServerSpeedCheckPolicy
{
    public static bool HasFreshDownload(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshDownloadSample(history, now, refreshInterval) is not null;
    }

    public static bool HasFreshUpload(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshUploadSample(history, now, refreshInterval) is not null;
    }

    /// <summary>Returns the newest reusable download sample in kbit/s, or null when none is recent.</summary>
    public static double? GetFreshDownloadKbps(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshDownloadSample(history, now, refreshInterval)?.Kbps;
    }

    /// <summary>Returns the newest reusable upload sample in kbit/s, or null when none is recent.</summary>
    public static double? GetFreshUploadKbps(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshUploadSample(history, now, refreshInterval)?.Kbps;
    }

    /// <summary>Returns the newest reusable download sample, or null when none is recent.</summary>
    public static SpeedSample? GetFreshDownloadSample(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshSample(history, now, refreshInterval, static result => result.DownloadKbps);
    }

    /// <summary>Returns the newest reusable upload sample, or null when none is recent.</summary>
    public static SpeedSample? GetFreshUploadSample(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshSample(history, now, refreshInterval, static result => result.UploadKbps);
    }

    private static SpeedSample? GetFreshSample(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval,
        Func<CheckResult, double?> sampleSelector)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(sampleSelector);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(refreshInterval, TimeSpan.Zero);

        var cutoff = now - refreshInterval;
        SpeedSample? newest = null;
        foreach (var result in history)
        {
            if (!result.Success || sampleSelector(result) is not > 0)
            {
                continue;
            }

            // SpeedMeasuredAt survives reused results, so a 30-minute reachability cycle
            // cannot keep resetting the refresh window forever. Legacy rows fall back to CheckedAt.
            var measuredAt = result.SpeedMeasuredAt ?? result.CheckedAt;
            if (measuredAt < cutoff)
            {
                continue;
            }

            if (newest is null || measuredAt > newest.Value.MeasuredAt)
            {
                newest = new SpeedSample(sampleSelector(result)!.Value, measuredAt);
            }
        }

        return newest;
    }
}
