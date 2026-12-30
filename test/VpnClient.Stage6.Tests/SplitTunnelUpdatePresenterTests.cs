using VpnClient.Contracts;
using VpnClient.UI.Services;
using Wpf.Ui.Controls;

namespace VpnClient.Stage6.Tests;

public sealed class SplitTunnelUpdatePresenterTests
{
    [Theory]
    [InlineData(SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart, "RuleSetOnlyNoRestart", InfoBarSeverity.Success, false, true)]
    [InlineData(SplitTunnelUpdateOutcome.RestartRequired, "RestartRequired", InfoBarSeverity.Warning, true, false)]
    [InlineData(SplitTunnelUpdateOutcome.RestartedConnectionsReset, "RestartedConnectionsReset", InfoBarSeverity.Warning, true, false)]
    [InlineData(SplitTunnelUpdateOutcome.NotConnected, "NotConnected", InfoBarSeverity.Success, false, true)]
    public void DescribeMapsOutcomeReasonAndFlags(
        SplitTunnelUpdateOutcome outcome,
        string localizationKey,
        InfoBarSeverity expectedSeverity,
        bool expectedStructuralWarning,
        bool expectedNoDisconnect)
    {
        var update = new SplitTunnelUpdateResult
        {
            Outcome = outcome,
            Reason = "details",
            ExistingConnectionsPreserved = outcome == SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart,
        };

        var presentation = SplitTunnelUpdatePresenter.Describe(update);

        Assert.Equal(LocalizationService.Instance.T(localizationKey) + " details", presentation.Message);
        Assert.Equal(expectedSeverity, presentation.Severity);
        Assert.Equal(expectedStructuralWarning, presentation.StructuralRestartWarning);
        Assert.Equal(expectedStructuralWarning, SplitTunnelUpdatePresenter.RequiresStructuralRestart(update));
        Assert.Equal(expectedNoDisconnect, presentation.NoDisconnectForRuleSet);
        Assert.Equal(expectedNoDisconnect, SplitTunnelUpdatePresenter.PreservesConnectionsWithoutRestart(update));
    }

    [Fact]
    public void DescribeTreatsMissingUpdateAsNotConnected()
    {
        var presentation = SplitTunnelUpdatePresenter.Describe(null);

        Assert.Equal(LocalizationService.Instance.T("NotConnected"), presentation.Message);
        Assert.Equal(InfoBarSeverity.Success, presentation.Severity);
        Assert.False(presentation.StructuralRestartWarning);
        Assert.True(presentation.NoDisconnectForRuleSet);
    }

    [Fact]
    public void DescribeUnknownOutcomeAsFailure()
    {
        var presentation = SplitTunnelUpdatePresenter.Describe(new SplitTunnelUpdateResult { Outcome = (SplitTunnelUpdateOutcome)99 });

        Assert.Equal(LocalizationService.Instance.T("OperationFailed"), presentation.Message);
        Assert.Equal(InfoBarSeverity.Success, presentation.Severity);
        Assert.False(presentation.StructuralRestartWarning);
        Assert.False(presentation.NoDisconnectForRuleSet);
    }
}
