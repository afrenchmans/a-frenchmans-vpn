namespace VpnClient.Service;

/// <summary>
/// Daily data lifecycle policy. Old check history and servers that disappeared from
/// subscription sources are removed so the database and background check cycles do
/// not grow forever. Favorites and manual servers are kept by default.
/// </summary>
public sealed record ServerMaintenanceOptions
{
    public bool Enabled { get; init; } = true;

    public TimeSpan StartupDelay { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(24);

    public TimeSpan CheckHistoryRetention { get; init; } = TimeSpan.FromDays(30);

    public TimeSpan ServerRetention { get; init; } = TimeSpan.FromDays(14);

    public bool KeepFavorites { get; init; } = true;

    public bool KeepManual { get; init; } = true;

    public void Validate()
    {
        if (StartupDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(StartupDelay));
        }

        if (Interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Interval));
        }

        if (CheckHistoryRetention <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(CheckHistoryRetention));
        }

        if (ServerRetention <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ServerRetention));
        }
    }
}
