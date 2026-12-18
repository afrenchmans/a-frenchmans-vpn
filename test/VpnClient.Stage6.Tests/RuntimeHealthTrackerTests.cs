using VpnClient.Service.Connection;

namespace VpnClient.Stage6.Tests;

public sealed class RuntimeHealthTrackerTests
{
    [Fact]
    public void FailuresTriggerOnlyAtThresholdAndSuccessResetsCounter()
    {
        var tracker = new RuntimeHealthTracker();

        Assert.False(tracker.RegisterProbe(healthy: false, failureThreshold: 3));
        Assert.Equal(1, tracker.ConsecutiveFailures);
        Assert.False(tracker.RegisterProbe(healthy: false, failureThreshold: 3));
        Assert.Equal(2, tracker.ConsecutiveFailures);
        Assert.True(tracker.RegisterProbe(healthy: false, failureThreshold: 3));
        Assert.Equal(3, tracker.ConsecutiveFailures);

        Assert.False(tracker.RegisterProbe(healthy: true, failureThreshold: 3));
        Assert.Equal(0, tracker.ConsecutiveFailures);

        tracker.RegisterProbe(healthy: false, failureThreshold: 3);
        tracker.Reset();
        Assert.Equal(0, tracker.ConsecutiveFailures);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void FailureThresholdMustBePositive(int threshold)
    {
        var tracker = new RuntimeHealthTracker();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => tracker.RegisterProbe(healthy: false, failureThreshold: threshold));
    }

    [Fact]
    public void DefaultOptionsAreValidAndRejectUnsafeValues()
    {
        var defaults = new RuntimeHealthOptions();
        defaults.Validate();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (defaults with { ProbeInterval = TimeSpan.FromSeconds(1) }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (defaults with { ProbeTimeout = TimeSpan.Zero }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (defaults with { ProbeTimeout = defaults.ProbeInterval + TimeSpan.FromSeconds(1) }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (defaults with { FailureThreshold = 0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            (defaults with { MaxFailoverAttempts = 0 }).Validate());
    }
}
