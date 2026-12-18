namespace VpnClient.Core.SplitTunneling;

public static class AppHelperCatalog
{
    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "msedgewebview2.exe", "chrome_crashpad_handler.exe", "chrome_crashpad.exe",
        "firefox.exe", "firefox_crashreporter.exe", "plugin-container.exe", "crashreporter.exe", "opera.exe", "opera_crashreporter.exe",
        "brave.exe", "vivaldi.exe", "browser.exe", "msedgewebview2.exe", "cefsharp.browsersubprocess.exe", "cefsharp.subprocess.exe",
    };

    private static readonly HashSet<string> MessengerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord.exe", "update.exe", "squirrel.exe", "squirreltemp.exe", "squirrel-update.exe", "slack.exe", "slack-helper.exe",
        "telegram.exe", "whatsapp.exe", "teams.exe", "ms-teams.exe", "msteams.exe", "teamshelper.exe", "zoom.exe", "zoom.exe",
        "cpthost.exe", "aomhost.exe", "sip.exe", "cefsharp.browsersubprocess.exe", "msedgewebview2.exe", "skype.exe", "skypeapp.exe",
    };

    private static readonly HashSet<string> GameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "steamservice.exe", "steamwebhelper.exe", "steamerrorreporter.exe", "gameoverlayui.exe", "gameoverlayui64.exe",
        "epicgameslauncher.exe", "epicwebhelper.exe", "epiconlineservices.exe", "epiccrashreportclient.exe", "easyanticheat.exe",
        "easyanticheat_eos.exe", "beservice.exe", "battleye.exe", "battleyeserver.exe", "battle.net.exe", "agent.exe", "overwolf.exe",
        "ealauncher.exe", "eabackgroundservice.exe", "eadesktop.exe", "uplay.exe", "ubisoftgamelauncher.exe", "ubisoftconnect.exe", "crashreporter.exe",
    };

    public static IReadOnlyList<AppMatch> FindHelpers(AppRule app)
    {
        if (app.MatchType == AppMatchType.ProcessPathRegex)
        {
            return [];
        }

        var primaryName = app.MatchType == AppMatchType.ProcessPath ? Path.GetFileName(app.Value) : app.Value;
        var fullPathName = app.ExePath is null ? primaryName : Path.GetFileName(app.ExePath);
        var name = fullPathName.Length > 0 ? fullPathName : primaryName;
        var helpers = new List<string>();

        if (name.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase) || name.Contains("chrome", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["chrome.exe", "chrome_crashpad_handler.exe", "chrome_crashpad.exe"]);
        }
        else if (name.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase) || name.Contains("msedge", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["msedge.exe", "msedgewebview2.exe", "msedge_proxy.exe", "msedge_pwa_launcher.exe"]);
        }
        else if (name.Equals("firefox.exe", StringComparison.OrdinalIgnoreCase) || name.Contains("firefox", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["firefox.exe", "firefox_crashreporter.exe", "plugin-container.exe", "crashreporter.exe"]);
        }
        else if (name.Equals("brave.exe", StringComparison.OrdinalIgnoreCase) || name.Contains("brave", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["brave.exe", "brave_crashpad_handler.exe", "brave_crashpad.exe", "brave_proxy.exe"]);
        }
        else if (name.Equals("opera.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["opera.exe", "opera_crashreporter.exe", "opera_autoupdate.exe", "opera_crashhandler.exe"]);
        }
        else if (name.Equals("vivaldi.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["vivaldi.exe", "vivaldi_crashpad_handler.exe", "vivaldi_update.exe"]);
        }
        else if (name.Equals("discord.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["discord.exe", "update.exe", "squirrel.exe", "squirreltemp.exe", "squirrel-update.exe", "msedgewebview2.exe"]);
        }
        else if (name.Equals("slack.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["slack.exe", "slack-helper.exe", "msedgewebview2.exe", "squirrel.exe", "update.exe"]);
        }
        else if (name.Equals("telegram.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["telegram.exe", "telegram.exe", "updater.exe", "tdata.exe"]);
        }
        else if (name.Equals("whatsapp.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["whatsapp.exe", "msedgewebview2.exe", "squirrel.exe", "update.exe"]);
        }
        else if (name.Equals("teams.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("ms-teams.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("msteams.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["teams.exe", "ms-teams.exe", "msteams.exe", "teamshelper.exe", "msedgewebview2.exe"]);
        }
        else if (name.Equals("zoom.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["zoom.exe", "cpthost.exe", "aomhost.exe", "sip.exe", "zoomaudiod.exe", "zoomoutlookimaddin.exe"]);
        }
        else if (name.Equals("steam.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["steam.exe", "steamservice.exe", "steamwebhelper.exe", "steamerrorreporter.exe", "gameoverlayui.exe", "gameoverlayui64.exe"]);
        }
        else if (name.Equals("epicgameslauncher.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["epicgameslauncher.exe", "epicwebhelper.exe", "epiconlineservices.exe", "epiccrashreportclient.exe"]);
        }
        else if (name.Equals("battle.net.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["battle.net.exe", "agent.exe", "overwolf.exe", "blizzarderror.exe"]);
        }
        else if (name.Equals("ealauncher.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("eadesktop.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["ealauncher.exe", "eadesktop.exe", "eabackgroundservice.exe", "eacrashreporter.exe"]);
        }
        else if (name.Equals("uplay.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("ubisoftgamelauncher.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("ubisoftconnect.exe", StringComparison.OrdinalIgnoreCase))
        {
            helpers.AddRange(["uplay.exe", "ubisoftgamelauncher.exe", "ubisoftconnect.exe", "ubisoftgamelauncher_crashreporter.exe"]);
        }

        // EasyAntiCheat / BattlEye are only added explicitly per game; they aren't safe global helpers.
        return helpers
            .Where(static helper => !string.IsNullOrWhiteSpace(helper))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static helper => AppMatch.ProcessName(helper))
            .ToList();
    }

    public static bool IsKnownBrowser(string processName) => BrowserProcesses.Contains(processName);

    public static bool IsKnownMessenger(string processName) => MessengerProcesses.Contains(processName);

    public static bool IsKnownGame(string processName) => GameProcesses.Contains(processName);
}
