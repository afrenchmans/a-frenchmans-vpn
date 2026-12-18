using System.Reflection;
using VpnClient.Contracts;
using VpnClient.Service.Connection;

namespace VpnClient.Stage6.Tests;

public sealed class FailoverPolicyTests
{
    private static readonly MethodInfo ShouldFailOverMethod = typeof(ConnectionManager).GetMethod(
        "ShouldFailOver",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("ShouldFailOver method missing.");

    [Theory]
    [InlineData(nameof(TunnelFailureKind.VerificationFailed), true)]
    [InlineData(nameof(TunnelFailureKind.ServerCheckFailed), true)]
    [InlineData(nameof(TunnelFailureKind.CoreStartFailed), true)]
    [InlineData(nameof(TunnelFailureKind.RouteOrDnsFailed), true)]
    [InlineData(nameof(TunnelFailureKind.InvalidConfig), true)]
    [InlineData(nameof(TunnelFailureKind.AdminRequired), false)]
    [InlineData(nameof(TunnelFailureKind.CoreMissing), false)]
    [InlineData(nameof(TunnelFailureKind.WintunMissing), false)]
    [InlineData(nameof(TunnelFailureKind.Unauthorized), false)]
    [InlineData(nameof(TunnelFailureKind.Canceled), false)]
    public void ServerLevelFailuresFailOverButGlobalInfrastructureFailuresDoNot(string code, bool expected)
    {
        var exception = new VpnConnectionException(code, "safe test");
        var result = (bool)ShouldFailOverMethod.Invoke(obj: null, parameters: [exception])!;

        Assert.Equal(expected, result);
    }

    [Fact]
    public void CancellationAndNonVpnFailuresFollowSafePolicy()
    {
        Assert.False((bool)ShouldFailOverMethod.Invoke(null, [new OperationCanceledException()])!);
        Assert.True((bool)ShouldFailOverMethod.Invoke(null, [new InvalidOperationException("safe test")])!);
    }
}
