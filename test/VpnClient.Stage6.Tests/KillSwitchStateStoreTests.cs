using VpnClient.Service.System;

namespace VpnClient.Stage6.Tests;

public sealed class KillSwitchStateStoreTests
{
    [Fact]
    public void ReadWriteRoundTripIsAtomicAndScopedToProvidedPath()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "kill-switch-enabled");
            Assert.False(KillSwitchStateStore.ReadEnabled(path));

            KillSwitchStateStore.WriteEnabled(enabled: true, path);
            Assert.True(KillSwitchStateStore.ReadEnabled(path));
            Assert.Equal("1", File.ReadAllText(path));
            Assert.False(File.Exists(path + ".tmp"));

            KillSwitchStateStore.WriteEnabled(enabled: false, path);
            Assert.False(KillSwitchStateStore.ReadEnabled(path));
            Assert.Equal("0", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
