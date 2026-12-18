using System.Reflection;
using VpnClient.Contracts;
using VpnClient.Service.Ipc;

namespace VpnClient.Stage6.Tests;

public sealed class IpcCommandCoverageTests
{
    [Fact]
    public void EveryIpcCommandIsAllowedByTheServiceDispatcher()
    {
        var allowedField = typeof(IpcServer).GetField(
            "AllowedCommands",
            BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("AllowedCommands field missing.");
        var allowed = (HashSet<string>)allowedField.GetValue(null)!;

        var commands = typeof(IpcCommands)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(commands);
        var missing = commands.Where(command => !allowed.Contains(command)).ToList();
        Assert.True(
            missing.Count == 0,
            "Commands missing from IpcServer.AllowedCommands: " + string.Join(", ", missing));
    }
}
