using VpnClient.Contracts;

namespace VpnClient.Service.Connection;

public sealed class VpnConnectionException : Exception
{
    public VpnConnectionException(string code, string safeMessage)
        : base(safeMessage)
    {
        Code = code;
    }

    public VpnConnectionException(string code, string safeMessage, Exception innerException)
        : base(safeMessage, innerException)
    {
        Code = code;
    }

    public string Code { get; }

    public static VpnConnectionException From(Exception exception, string fallbackCode = nameof(TunnelFailureKind.Internal))
    {
        return exception as VpnConnectionException ?? new VpnConnectionException(fallbackCode, SafeMessage(exception), exception);
    }

    private static string SafeMessage(Exception exception)
    {
        return exception switch
        {
            FileNotFoundException => "Required core, driver, or config file was not found.",
            UnauthorizedAccessException => "Required permissions or file access are missing.",
            TimeoutException => "Operation timed out.",
            OperationCanceledException => "Operation was canceled.",
            _ => "VPN connection failed. Check sanitized logs.",
        };
    }
}
