using System.Diagnostics;
using System.Net.Sockets;

namespace VpnClient.Core.Checking;

public sealed class SocketsTcpHandshakeChecker : ITcpHandshakeChecker
{
    public async Task<TcpCheckResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535 || timeout <= TimeSpan.Zero)
        {
            return new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.Unsupported };
        }

        var normalizedHost = host.Trim();
        if (normalizedHost.Length >= 2 && normalizedHost[0] == '[' && normalizedHost[^1] == ']')
        {
            normalizedHost = normalizedHost[1..^1];
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            await client.ConnectAsync(normalizedHost, port, timeoutSource.Token).ConfigureAwait(false);
            stopwatch.Stop();
            return new TcpCheckResult
            {
                Connected = true,
                LatencyMs = checked((int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue)),
                FailureKind = CheckFailureKind.None,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "TCP connection timed out." };
        }
        catch (SocketException ex) when (IsDnsError(ex.SocketErrorCode))
        {
            return new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.Dns, ErrorSanitized = "DNS resolution failed." };
        }
        catch (SocketException)
        {
            return new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.TcpConnect, ErrorSanitized = "TCP connection failed." };
        }
        catch (ArgumentException)
        {
            return new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.Unsupported, ErrorSanitized = "Invalid TCP destination." };
        }
    }

    private static bool IsDnsError(SocketError error)
    {
        return error is SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoRecovery or SocketError.AddressFamilyNotSupported;
    }
}
