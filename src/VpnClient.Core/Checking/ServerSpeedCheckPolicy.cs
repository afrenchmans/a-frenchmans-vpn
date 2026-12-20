namespace VpnClient.Core.Checking;

/// <summary>
/// Decides whether a stored speed sample is recent enough to be reused instead of
/// downloading the speed payload again. Speed measurements are the most expensive
/// part of an interactive L2 check, so they are throttled per server.
/// </summary>
public static class ServerSpeedCheckPolicy
{
    public static bool HasFreshDownload(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshDownloadKbps(history, now, refreshInterval) is not null;
    }

    public static bool HasFreshUpload(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshUploadKbps(history, now, refreshInterval) is not null;
    }

    /// <summary>Returns the newest reusable download sample in kbit/s, or null when none is recent.</summary>
    public static double? GetFreshDownloadKbps(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshSample(history, now, refreshInterval, static result => result.DownloadKbps);
    }

    /// <summary>Returns the newest reusable upload sample in kbit/s, or null when none is recent.</summary>
    public static double? GetFreshUploadKbps(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval)
    {
        return GetFreshSample(history, now, refreshInterval, static result => result.UploadKbps);
    }

    private static double? GetFreshSample(
        IEnumerable<CheckResult> history,
        DateTimeOffset now,
        TimeSpan refreshInterval,
        Func<CheckResult, double?> sampleSelector)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(sampleSelector);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(refreshInterval, TimeSpan.Zero);

        var cutoff = now - refreshInterval;
        return history
            .Where(result =>
                result.Success
                && result.CheckedAt >= cutoff
                && sampleSelector(result) is > 0)
            .OrderByDescending(static result => result.CheckedAt)
            .Select(sampleSelector)
            .FirstOrDefault();
    }
}
