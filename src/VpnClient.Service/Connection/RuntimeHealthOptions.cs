namespace VpnClient.Service.Connection;

/// <summary>
/// Runtime tunnel supervision. While connected the service probes the VPN through its own
/// loopback proxy; after <see cref="FailureThreshold"/> consecutive failures it reconnects or
/// switches to the next server from the Connect Best failover order.
/// </summary>
public sealed record RuntimeHealthOptions
{
    public bool Enabled { get; init; } = true;

    public TimeSpan ProbeInterval { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public int FailureThreshold { get; init; } = 3;

    public int MaxFailoverAttempts { get; init; } = 5;

    public void Validate()
    {
        if (ProbeInterval < TimeSpan.FromSeconds(2))
        {
            throw new ArgumentOutOfRangeException(nameof(ProbeInterval), "Probe interval must be at least 2 seconds.");
        }

        if (ProbeTimeout <= TimeSpan.Zero || ProbeTimeout > ProbeInterval)
        {
            throw new ArgumentOutOfRangeException(nameof(ProbeTimeout), "Probe timeout must be positive and must not exceed the probe interval.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(FailureThreshold, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxFailoverAttempts, 1);
    }
}
