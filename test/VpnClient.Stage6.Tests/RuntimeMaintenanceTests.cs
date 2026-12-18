using System.Text.Json;
using VpnClient.Contracts;
using VpnClient.Core.Models;
using VpnClient.Core.SingBox;
using VpnClient.Service.Connection;
using VpnClient.Service.CoreProcess;
using VpnClient.Service.System;

namespace VpnClient.Stage6.Tests;

public sealed class RuntimeMaintenanceTests
{
    [Fact]
    public void ParsesClashApiCumulativeTrafficCounters()
    {
        const string json = """{"downloadTotal":12345,"uploadTotal":6789,"connections":[]}""";

        var parsed = ClashApiTrafficParser.TryParse(json, out var download, out var upload);

        Assert.True(parsed);
        Assert.Equal(12345, download);
        Assert.Equal(6789, upload);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"downloadTotal":100}""")]
    [InlineData("""{"downloadTotal":-1,"uploadTotal":5}""")]
    [InlineData("""{"downloadTotal":"100","uploadTotal":5}""")]
    public void RejectsInvalidClashApiTrafficPayloads(string json)
    {
        Assert.False(ClashApiTrafficParser.TryParse(json, out _, out _));
    }

    [Fact]
    public void RendersLoopbackClashApiControllerWithSecretForTrafficSampling()
    {
        var server = new ServerConfig
        {
            Id = "traffic-test",
            Protocol = ServerProtocol.VLess,
            Host = "example.com",
            Port = 443,
            DisplayName = "Traffic test",
            Parameters = new Dictionary<string, string>
            {
                ["uuid"] = "11111111-1111-4111-8111-111111111111",
                ["encryption"] = "none",
            },
        };

        using var document = JsonDocument.Parse(SingBoxConfigRenderer.Render(server, new SingBoxRenderOptions
        {
            ClashApiPort = 23456,
            ClashApiSecret = "loopback-secret",
        }));
        var clashApi = document.RootElement.GetProperty("experimental").GetProperty("clash_api");
        Assert.Equal("127.0.0.1:23456", clashApi.GetProperty("external_controller").GetString());
        Assert.Equal("loopback-secret", clashApi.GetProperty("secret").GetString());
    }

    [Fact]
    public async Task CorruptRecoveryJournalAndTempFileAreRemovedDuringRecovery()
    {
        var directory = CreateTempDirectory();
        try
        {
            var journalPath = Path.Combine(directory, "network-recovery.json");
            var temporaryPath = journalPath + ".tmp";
            await File.WriteAllTextAsync(journalPath, "{ corrupt");
            await File.WriteAllTextAsync(temporaryPath, "leftover");

            using (var recovery = new RecoveryManager(directory))
            {
                Assert.True(recovery.HasPendingJournal);
                await recovery.RecoverAsync();
                Assert.False(recovery.HasPendingJournal);
            }

            Assert.False(File.Exists(journalPath));
            Assert.False(File.Exists(temporaryPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StaleRuntimeArtifactsAreRemovedButFreshProbesAndUnknownFilesRemain()
    {
        var directory = CreateTempDirectory();
        try
        {
            var runtimeDirectory = Path.Combine(directory, "runtime");
            Directory.CreateDirectory(runtimeDirectory);
            var options = new SingBoxOptions
            {
                ExecutablePath = Path.Combine(directory, "sing-box.exe"),
                WorkingDirectory = Path.Combine(runtimeDirectory, "core-work"),
                RuntimeDirectory = runtimeDirectory,
            };

            var configPath = Path.Combine(runtimeDirectory, "sing-box-runtime.json");
            var temporaryConfigPath = configPath + ".tmp";
            var checkPath = Path.Combine(runtimeDirectory, "check-abc.json");
            var keepPath = Path.Combine(runtimeDirectory, "keep.txt");
            await File.WriteAllTextAsync(configPath, "{}");
            await File.WriteAllTextAsync(temporaryConfigPath, "{}");
            await File.WriteAllTextAsync(checkPath, "{}");
            await File.WriteAllTextAsync(keepPath, "keep");

            var probesDirectory = Path.Combine(runtimeDirectory, "probes");
            var staleProbe = Path.Combine(probesDirectory, "stale");
            var freshProbe = Path.Combine(probesDirectory, "fresh");
            Directory.CreateDirectory(staleProbe);
            Directory.CreateDirectory(freshProbe);
            await File.WriteAllTextAsync(Path.Combine(staleProbe, "work.json"), "{}");
            await File.WriteAllTextAsync(Path.Combine(freshProbe, "work.json"), "{}");
            Directory.SetLastWriteTimeUtc(staleProbe, DateTime.UtcNow.AddHours(-2));

            await using (var process = new SingBoxProcess(options))
            {
                Assert.True(process.CleanupStaleRuntimeFiles());
            }

            Assert.False(File.Exists(configPath));
            Assert.False(File.Exists(temporaryConfigPath));
            Assert.False(File.Exists(checkPath));
            Assert.True(File.Exists(keepPath));
            Assert.False(Directory.Exists(staleProbe));
            Assert.True(Directory.Exists(freshProbe));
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

