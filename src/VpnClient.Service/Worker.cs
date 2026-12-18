namespace VpnClient.Service;

// Unused scaffolding; IPC hosting is provided by IpcServer + EventPipeServer.
public sealed class Worker : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.CompletedTask;
    }
}
