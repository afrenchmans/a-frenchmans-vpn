using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;

namespace VpnClient.UI.Services;

public sealed class QrCodeService
{
    private readonly BarcodeReaderGeneric _reader = new()
    {
        AutoRotate = true,
        Options = { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true, TryInverted = true },
    };

    public string? Decode(BitmapSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        BitmapSource converted = source;
        if (source.Format != PixelFormats.Bgra32)
        {
            converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        }

        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        try
        {
            var result = _reader.Decode(pixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
            return string.IsNullOrWhiteSpace(result?.Text) ? null : result!.Text.Trim();
        }
        catch (ReaderException)
        {
            return null;
        }
    }

    public async Task<string?> DecodeFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(System.IO.Path.GetFullPath(path), UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();

        // Decode не блокирует UI: конвертация/CopyPixels дешёвые; тяжёлый поиск выносим в поток.
        var snapshot = BitmapFrame.Create(bitmap);
        snapshot.Freeze();
        return await Task.Run(() => Decode(snapshot), cancellationToken).ConfigureAwait(true);
    }
}
