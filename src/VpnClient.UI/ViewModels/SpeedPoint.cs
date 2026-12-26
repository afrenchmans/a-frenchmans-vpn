namespace VpnClient.UI.ViewModels;

/// <summary>Один замер скорости для мини-графика на главной.</summary>
public readonly record struct SpeedPoint(DateTimeOffset Timestamp, double DownloadKbps, double UploadKbps);
