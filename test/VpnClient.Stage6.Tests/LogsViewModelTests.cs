using VpnClient.UI.Services;
using VpnClient.UI.ViewModels;
using Wpf.Ui.Controls;

namespace VpnClient.Stage6.Tests;

public sealed class LogsViewModelTests
{
    [Fact]
    public void LevelAndSearchFiltersUpdateVisibleLogsAndCounters()
    {
        using var ipc = new IpcService();
        var viewModel = new LogsViewModel(ipc);
        viewModel.Add("[info] started");
        viewModel.Add("level=warn slow");
        viewModel.Add("level=error boom");
        viewModel.Add("[debug] detail");
        viewModel.Add("plain message");
        viewModel.Add(string.Empty);
        viewModel.Add(null);

        var loc = LocalizationService.Instance;
        Assert.Equal(5, viewModel.TotalCount);
        Assert.Equal(5, viewModel.VisibleCount);
        Assert.False(viewModel.IsLogListEmpty);
        Assert.Equal(loc.T("LogsCount", 5, 5), viewModel.CountText);

        viewModel.LevelFilter = LogLevelFilter.Error;
        Assert.Equal(1, viewModel.VisibleCount);
        Assert.Equal("level=error boom", Assert.Single(viewModel.FilteredLogs));
        Assert.Equal(loc.T("LogsCount", 1, 5), viewModel.CountText);

        viewModel.LevelFilter = LogLevelFilter.Warning;
        Assert.Equal("level=warn slow", Assert.Single(viewModel.FilteredLogs));

        viewModel.LevelFilter = LogLevelFilter.Debug;
        Assert.Equal("[debug] detail", Assert.Single(viewModel.FilteredLogs));

        viewModel.LevelFilter = LogLevelFilter.Info;
        Assert.Equal(2, viewModel.VisibleCount);
        Assert.Contains("[info] started", viewModel.FilteredLogs);
        Assert.Contains("plain message", viewModel.FilteredLogs);

        viewModel.LevelFilter = LogLevelFilter.All;
        viewModel.SearchText = "started";
        Assert.Equal("[info] started", Assert.Single(viewModel.FilteredLogs));

        viewModel.LevelFilter = LogLevelFilter.Error;
        Assert.Equal(0, viewModel.VisibleCount);
        Assert.True(viewModel.IsLogListEmpty);
        Assert.Equal(loc.T("LogsCount", 0, 5), viewModel.CountText);

        viewModel.SearchText = string.Empty;
        viewModel.LevelFilter = LogLevelFilter.All;
        Assert.Equal(5, viewModel.VisibleCount);
        Assert.False(viewModel.IsLogListEmpty);

        viewModel.ClearView();
        Assert.Equal(0, viewModel.TotalCount);
        Assert.Equal(0, viewModel.VisibleCount);
        Assert.True(viewModel.IsLogListEmpty);
        Assert.Equal(loc.T("LogsCount", 0, 0), viewModel.CountText);
    }

    [Fact]
    public void CopyAllWithNoVisibleLogsShowsWarningWithoutTouchingClipboard()
    {
        using var ipc = new IpcService();
        var viewModel = new LogsViewModel(ipc);

        viewModel.CopyAll();

        Assert.True(viewModel.IsStatusOpen);
        Assert.Equal(InfoBarSeverity.Warning, viewModel.StatusSeverity);
        Assert.Equal(LocalizationService.Instance.T("LogsEmpty"), viewModel.StatusMessage);
    }

    [Fact]
    public void BuildSanitizedExportContainsAllLinesAndTrailingNewLine()
    {
        using var ipc = new IpcService();
        var viewModel = new LogsViewModel(ipc);
        viewModel.Add("first");
        viewModel.Add("second");

        var export = viewModel.BuildSanitizedExport();

        Assert.Equal("first" + Environment.NewLine + "second" + Environment.NewLine, export);
    }
}
