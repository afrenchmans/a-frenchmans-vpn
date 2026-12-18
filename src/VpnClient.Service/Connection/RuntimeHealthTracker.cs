namespace VpnClient.Service.Connection;

/// <summary>
/// Counts consecutive failed health probes. A single successful probe resets the counter so
/// short packet loss does not churn the active connection.
/// </summary>
public sealed class RuntimeHealthTracker
{
    private int _consecutiveFailures;

    public int ConsecutiveFailures => _consecutiveFailures;

    public bool RegisterProbe(bool healthy, int failureThreshold)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failureThreshold, 1);

        if (healthy)
        {
            _consecutiveFailures = 0;
            return false;
        }

        if (_consecutiveFailures < int.MaxValue)
        {
            _consecutiveFailures++;
        }

        return _consecutiveFailures >= failureThreshold;
    }

    public void Reset() => _consecutiveFailures = 0;
}
