using VpnClient.Service.System;

namespace VpnClient.Stage6.Tests;

public sealed class RuntimeHealthStateStoreTests
{
    [Fact]
    public void MissingFileUsesConfiguredFallback()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "runtime-health-enabled");
            Assert.True(RuntimeHealthStateStore.ReadEnabled(fallback: true, path));
            Assert.False(RuntimeHealthStateStore.ReadEnabled(fallback: false, path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ReadWriteRoundTripIsAtomicAndInvalidContentFallsBack()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "runtime-health-enabled");

            RuntimeHealthStateStore.WriteEnabled(enabled: true, path);
            Assert.True(RuntimeHealthStateStore.ReadEnabled(fallback: false, path));
            Assert.Equal("1", File.ReadAllText(path));
            Assert.False(File.Exists(path + ".tmp"));

            RuntimeHealthStateStore.WriteEnabled(enabled: false, path);
            Assert.False(RuntimeHealthStateStore.ReadEnabled(fallback: true, path));
            Assert.Equal("0", File.ReadAllText(path));

            File.WriteAllText(path, "unexpected");
            Assert.True(RuntimeHealthStateStore.ReadEnabled(fallback: true, path));
            Assert.False(RuntimeHealthStateStore.ReadEnabled(fallback: false, path));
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
