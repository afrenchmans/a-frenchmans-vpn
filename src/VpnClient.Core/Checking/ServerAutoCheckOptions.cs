namespace VpnClient.Core.Checking;

/// <summary>
/// Background server checking policy. Working servers are rechecked regularly
/// (30 minutes by default) so their quality data stays fresh, while failing
/// servers are retried less often (120 minutes) to avoid wasting probes.
/// Servers whose background check fails are removed automatically; favorites
/// and manually added servers are kept by default.
/// </summary>
public sealed record ServerAutoCheckOptions
{
    public bool Enabled { get; init; } = true;

    public bool RemoveFailedServers { get; init; } = true;

    public bool KeepFavorites { get; init; } = true;

    public bool KeepManual { get; init; } = true;

    public TimeSpan StartupDelay { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(1);

    public TimeSpan SuccessRecheckInterval { get; init; } = TimeSpan.FromMinutes(30);

    public TimeSpan FailureRecheckInterval { get; init; } = TimeSpan.FromHours(2);

    public int BatchSize { get; init; } = 8;

    public TimeSpan BatchDelay { get; init; } = TimeSpan.FromSeconds(2);

    public int MaxChecksPerCycle { get; init; } = 128;

    public void Validate()
    {
        if (StartupDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(StartupDelay));
        }

        if (PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(PollInterval));
        }

        if (SuccessRecheckInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(SuccessRecheckInterval));
        }

        if (FailureRecheckInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(FailureRecheckInterval));
        }

        if (BatchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BatchSize));
        }

        if (BatchDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(BatchDelay));
        }

        if (MaxChecksPerCycle <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxChecksPerCycle));
        }
    }
}
