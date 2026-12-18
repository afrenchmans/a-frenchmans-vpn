using System.Reflection;
using System.Security.Cryptography;
using VpnClient.Core.Security;

namespace VpnClient.Stage6.Tests;

public sealed class CoreArtifactVerifierTests
{
    [Fact]
    public async Task AtomicWriterEmitsUtf8WithoutBom()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "config.json");
            var method = typeof(VpnClient.Service.CoreProcess.SingBoxProcess).GetMethod(
                "WriteAtomicAsync",
                BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("WriteAtomicAsync missing.");

            var task = (Task)method.Invoke(null, [path, "{\"value\":1}", CancellationToken.None])!;
            await task;
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.True(bytes.Length >= 3);
            Assert.False(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void VerifiesMatchingSha256AndRejectsMismatchWithoutRevealingContent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "VpnClientStage6Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "artifact.bin");
            var content = RandomNumberGenerator.GetBytes(4096);
            File.WriteAllBytes(path, content);
            var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

            CoreArtifactVerifier.VerifySha256(path, hash);
            var exception = Assert.Throws<InvalidOperationException>(() => CoreArtifactVerifier.VerifySha256(path, new string('0', 64)));

            Assert.Contains("SHA-256 mismatch", exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexString(content), exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
