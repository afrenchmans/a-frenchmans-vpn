namespace VpnClient.Core.SplitTunneling;

public static class SplitTunnelRuleSetWriter
{
    public static SplitTunnelRuleSets Write(string directory, SplitTunnelProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(profile);
        SplitTunnelingRenderer.Validate(profile);
        Directory.CreateDirectory(directory);
        var ruleSets = SplitTunnelingRenderer.BuildRuleSets(profile);
        WriteAtomic(Path.Combine(directory, SplitTunnelRuleSets.AppsFileName), ruleSets.AppsJson);
        WriteAtomic(Path.Combine(directory, SplitTunnelRuleSets.DomainsFileName), ruleSets.DomainsJson);
        WriteAtomic(Path.Combine(directory, SplitTunnelRuleSets.IpsFileName), ruleSets.IpsJson);
        return ruleSets;
    }

    private static void WriteAtomic(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, content);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        File.Move(temporary, path);
    }
}
