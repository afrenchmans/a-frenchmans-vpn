using System.IO.Pipes;
using VpnClient.Contracts;

namespace VpnClient.UI.Services;

/// <summary>
/// Подписка на \\.\pipe\VpnClient.Service.Events. При обрыве — автоматический reconnect;
/// polling fallback делает основной ViewModel, если события не приходят.
/// </summary>
public sealed class EventPipeService : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly Func<IpcEvent, Task> _onEvent;
    private readonly CancellationTokenSource _stopping = new();

    private Task? _listening;

    public EventPipeService(Func<IpcEvent, Task> onEvent, string pipeName = Ipc.EventPipeName)
    {
        _onEvent = onEvent ?? throw new ArgumentNullException(nameof(onEvent));
        _pipeName = pipeName;
    }

    public bool IsConnected { get; private set; }

    public DateTimeOffset? LastEventAt { get; private set; }

    public void Start()
    {
        _listening ??= Task.Run(() => ListenLoopAsync(_stopping.Token));
    }

    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(
                    ".",
                    _pipeName,
                    PipeDirection.In,
                    PipeOptions.Asynchronous);

                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                await pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);
                IsConnected = true;

                while (!cancellationToken.IsCancellationRequested && pipe.IsConnected)
                {
                    var ipcEvent = await PipeFraming.ReadMessageAsync<IpcEvent>(pipe, cancellationToken).ConfigureAwait(false);
                    if (ipcEvent is null)
                    {
                        break;
                    }

                    LastEventAt = DateTimeOffset.UtcNow;
                    await _onEvent(ipcEvent).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Сервис может быть недоступен; polling fallback продолжит обновлять состояние.
            }
            catch
            {
                // UI не должен падать из-за события; polling fallback остаётся активным.
            }
            finally
            {
                IsConnected = false;
            }

            try
            {
                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_listening is not null)
        {
            try
            {
                await _listening.ConfigureAwait(false);
            }
            catch
            {
                // Shutdown.
            }
        }

        _stopping.Dispose();
    }
}
