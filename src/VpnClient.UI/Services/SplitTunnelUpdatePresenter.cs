using VpnClient.Contracts;
using Wpf.Ui.Controls;

namespace VpnClient.UI.Services;

public sealed record SplitTunnelUpdatePresentation(
    string Message,
    InfoBarSeverity Severity,
    bool StructuralRestartWarning,
    bool NoDisconnectForRuleSet);

/// <summary>
/// Single mapping from a split-tunneling rule update result to user-facing text and severity.
/// Shared by the Programs and Settings view models.
/// </summary>
public static class SplitTunnelUpdatePresenter
{
    public static SplitTunnelUpdatePresentation Describe(SplitTunnelUpdateResult? update, LocalizationService? localization = null)
    {
        update ??= new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.NotConnected };
        var loc = localization ?? LocalizationService.Instance;
        var message = update.Outcome switch
        {
            SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart => loc.T("RuleSetOnlyNoRestart"),
            SplitTunnelUpdateOutcome.RestartRequired => loc.T("RestartRequired"),
            SplitTunnelUpdateOutcome.RestartedConnectionsReset => loc.T("RestartedConnectionsReset"),
            SplitTunnelUpdateOutcome.NotConnected => loc.T("NotConnected"),
            _ => loc.T("OperationFailed"),
        };
        if (!string.IsNullOrWhiteSpace(update.Reason))
        {
            message += " " + IpcService.Sanitize(update.Reason);
        }

        var structural = RequiresStructuralRestart(update);
        return new SplitTunnelUpdatePresentation(
            message,
            structural ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
            structural,
            PreservesConnectionsWithoutRestart(update));
    }

    public static bool RequiresStructuralRestart(SplitTunnelUpdateResult? update) =>
        update?.Outcome is SplitTunnelUpdateOutcome.RestartRequired or SplitTunnelUpdateOutcome.RestartedConnectionsReset;

    public static bool PreservesConnectionsWithoutRestart(SplitTunnelUpdateResult? update) =>
        update?.Outcome is SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart or SplitTunnelUpdateOutcome.NotConnected;
}
