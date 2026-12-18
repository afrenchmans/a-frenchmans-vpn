using System.Windows;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace VpnClient.UI.Services;

public sealed class ThemeService
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1822", Justification = "DI service API; instance state is intentionally not required.")]
    public void Apply(string? theme)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(() => Apply(theme));
            return;
        }

        switch (theme)
        {
            case UiSettings.ThemeDark:
                ApplicationThemeManager.Apply(ApplicationTheme.Dark);
                break;
            case UiSettings.ThemeLight:
                ApplicationThemeManager.Apply(ApplicationTheme.Light);
                break;
            default:
                ApplicationThemeManager.ApplySystemTheme();
                break;
        }

        if (Application.Current is { } app)
        {
            foreach (Window window in app.Windows)
            {
                SyncTitleBar(window);
            }
        }
    }

    internal static void SyncTitleBar(Window window)
    {
        if (ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark)
        {
            WindowBackgroundManager.ApplyDarkThemeToWindow(window);
        }
        else
        {
            WindowBackgroundManager.RemoveDarkThemeFromWindow(window);
        }
    }
}
