using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VpnClient.UI.Models;

namespace VpnClient.UI.Services;

/// <summary>
/// Извлечение и кэширование иконок приложений.
/// Win32 .exe: SHGetFileInfo + CreateBitmapSourceFromHIcon; PNG кэш в %LocalAppData%\VpnClient\IconCache.
/// Packaged / UWP: conditional — если сервис дал доступный IconPath (png/jpg/ico), он используется; иначе fallback.
/// </summary>
public sealed class AppIconService
{
    private readonly ConcurrentDictionary<string, ImageSource?> _memoryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _cacheDirectory;

    private readonly Lazy<ImageSource> _defaultIcon = new(() => CreateDefaultIcon());
    private readonly Lazy<ImageSource> _packagedIcon = new(() => CreateDefaultIcon(0x4F7FC4));

    public AppIconService()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _cacheDirectory = Path.Combine(string.IsNullOrEmpty(localAppData) ? AppContext.BaseDirectory : localAppData, "VpnClient", "IconCache");
    }

    public ImageSource DefaultIcon => _defaultIcon.Value;

    public ImageSource PackagedIcon => _packagedIcon.Value;

    public ImageSource? GetIcon(ApplicationInfo app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var key = BuildKey(app);
        if (_memoryCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var icon = LoadIcon(app);
        _memoryCache[key] = icon;
        return icon;
    }

    private static string BuildKey(ApplicationInfo app)
    {
        var source = string.Join("|", app.ExePath, app.IconPath, app.ProcessName, app.IsPackaged, app.PackageId, app.PackageFullName);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..32];
    }

    private ImageSource? LoadIcon(ApplicationInfo app)
    {
        // Packaged / UWP: conditional. Не пытаемся открывать ms-resource / PRI; только реальный файловый asset.
        if (app.IsPackaged)
        {
            var packagedAsset = app.IconPath;
            if (!string.IsNullOrWhiteSpace(packagedAsset) && File.Exists(Environment.ExpandEnvironmentVariables(packagedAsset)))
            {
                return TryLoadImageFromFile(packagedAsset) ?? PackagedIcon;
            }

            if (!string.IsNullOrWhiteSpace(app.ExePath) && File.Exists(app.ExePath))
            {
                return ExtractWin32Icon(app.ExePath) ?? PackagedIcon;
            }

            return PackagedIcon;
        }

        var iconPath = app.IconPath;
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(Environment.ExpandEnvironmentVariables(iconPath)))
        {
            if (Path.GetExtension(iconPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return ExtractWin32Icon(iconPath) ?? DefaultIcon;
            }

            return TryLoadImageFromFile(iconPath) ?? DefaultIcon;
        }

        var exePath = app.ExePath;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(Environment.ExpandEnvironmentVariables(exePath)))
        {
            return ExtractWin32Icon(exePath) ?? DefaultIcon;
        }

        return DefaultIcon;
    }

    private ImageSource? ExtractWin32Icon(string exePath)
    {
        var expanded = Environment.ExpandEnvironmentVariables(exePath.Trim().Trim('"'));
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(expanded);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!File.Exists(fullPath))
        {
            return null;
        }

        var cachePath = TryGetDiskCachePath(fullPath);
        if (cachePath is not null && File.Exists(cachePath))
        {
            return TryLoadImageFromFile(cachePath);
        }

        IntPtr hIcon = IntPtr.Zero;
        try
        {
            var info = new ShFileInfo();
            var result = SHGetFileInfo(fullPath, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon | ShgfiLargeIcon);
            if (result == IntPtr.Zero || info.IconHandle == IntPtr.Zero)
            {
                return null;
            }

            hIcon = info.IconHandle;
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
            if (source is null)
            {
                return null;
            }

            source.Freeze();

            if (cachePath is not null)
            {
                TryWritePngCache(source, cachePath);
            }

            return source;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (hIcon != IntPtr.Zero)
            {
                _ = DestroyIcon(hIcon);
            }
        }
    }

    private string? TryGetDiskCachePath(string fullPath)
    {
        try
        {
            var lastWrite = File.GetLastWriteTimeUtc(fullPath).Ticks;
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath + "|" + lastWrite)))[..32];
            Directory.CreateDirectory(_cacheDirectory);
            return Path.Combine(_cacheDirectory, key + ".png");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static void TryWritePngCache(ImageSource source, string cachePath)
    {
        try
        {
            if (source is not BitmapSource bitmap)
            {
                return;
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var temporary = cachePath + ".tmp";
            using (var stream = File.Create(temporary))
            {
                encoder.Save(stream);
            }

            File.Move(temporary, cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Кэш иконок — оптимизация; UI не падает.
        }
    }

    private static BitmapImage? TryLoadImageFromFile(string path)
    {
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path);
            if (!File.Exists(expanded))
            {
                return null;
            }

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.GetFullPath(expanded), UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static System.Windows.Media.Imaging.RenderTargetBitmap CreateDefaultIcon(int colorArgb = unchecked((int)0xFF6E6E6E))
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var background = new SolidColorBrush(Color.FromArgb(
                (byte)((colorArgb >> 24) & 0xFF),
                (byte)((colorArgb >> 16) & 0xFF),
                (byte)((colorArgb >> 8) & 0xFF),
                (byte)(colorArgb & 0xFF)));
            background.Freeze();
            context.DrawRoundedRectangle(background, null, new Rect(1, 1, 30, 30), 6, 6);
            var text = new FormattedText(
                "•",
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                18,
                Brushes.White,
                1.0);
            context.DrawText(text, new Point(8, 3));
        }

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr IconHandle;
        public int IconIndex;
        public uint Attributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string path,
        uint fileAttributes,
        ref ShFileInfo fileInfo,
        uint fileInfoSize,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr iconHandle);
}
