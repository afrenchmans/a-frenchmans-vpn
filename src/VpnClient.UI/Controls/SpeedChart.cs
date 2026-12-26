using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VpnClient.UI.ViewModels;

namespace VpnClient.UI.Controls;

/// <summary>
/// Мини-график скорости за скользящее окно 60 секунд (загрузка/отдача).
/// Рисуется через OnRender, без сторонних библиотек.
/// </summary>
public sealed class SpeedChart : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples),
        typeof(IEnumerable),
        typeof(SpeedChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSamplesChanged));

    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private INotifyCollectionChanged? _observable;

    public IEnumerable? Samples
    {
        get => (IEnumerable?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    private static void OnSamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (SpeedChart)d;
        if (chart._observable is not null)
        {
            chart._observable.CollectionChanged -= chart.OnCollectionChanged;
            chart._observable = null;
        }

        if (e.NewValue is INotifyCollectionChanged observable)
        {
            chart._observable = observable;
            observable.CollectionChanged += chart.OnCollectionChanged;
        }

        chart.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2 || height <= 2)
        {
            return;
        }

        var gridBrush = FindBrush("CardStrokeColorDefaultBrush", Color.FromRgb(0x44, 0x48, 0x4F));
        var downloadBrush = FindBrush("AccentFillColorDefaultBrush", Color.FromRgb(0x4C, 0x9A, 0xFF));
        var uploadBrush = FindBrush("SystemFillColorSuccessBrush", Color.FromRgb(0x4C, 0xC2, 0x7C));

        var gridPen = new Pen(gridBrush, 1);
        gridPen.Freeze();
        for (var i = 1; i <= 3; i++)
        {
            var y = height * i / 4.0;
            drawingContext.DrawLine(gridPen, new Point(0, y), new Point(width, y));
        }

        var points = new List<SpeedPoint>();
        if (Samples is not null)
        {
            foreach (var item in Samples)
            {
                if (item is SpeedPoint point && double.IsFinite(point.DownloadKbps) && double.IsFinite(point.UploadKbps))
                {
                    points.Add(point);
                }
            }
        }

        if (points.Count == 0)
        {
            return;
        }

        var maxValue = 1.0;
        foreach (var point in points)
        {
            maxValue = Math.Max(maxValue, Math.Max(point.DownloadKbps, point.UploadKbps));
        }

        maxValue *= 1.1;
        var latest = points[^1].Timestamp;
        var start = latest - Window;

        var downloadGeometry = new StreamGeometry();
        using (var context = downloadGeometry.Open())
        {
            var first = true;
            foreach (var point in points)
            {
                var x = MapX(point.Timestamp, start, latest, width);
                var y = MapY(point.DownloadKbps, maxValue, height);
                if (first)
                {
                    context.BeginFigure(new Point(x, height), isFilled: true, isClosed: true);
                    context.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: false);
                    first = false;
                }
                else
                {
                    context.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
                }
            }

            var lastX = MapX(points[^1].Timestamp, start, latest, width);
            context.LineTo(new Point(lastX, height), isStroked: false, isSmoothJoin: false);
        }

        downloadGeometry.Freeze();
        var fillBrush = new SolidColorBrush(Color.FromArgb(46, downloadBrush.Color.R, downloadBrush.Color.G, downloadBrush.Color.B));
        fillBrush.Freeze();
        drawingContext.DrawGeometry(fillBrush, null, downloadGeometry);

        DrawLine(drawingContext, points, static point => point.DownloadKbps, downloadBrush, 2.0, start, latest, maxValue, width, height);
        DrawLine(drawingContext, points, static point => point.UploadKbps, uploadBrush, 1.6, start, latest, maxValue, width, height);
    }

    private static void DrawLine(
        DrawingContext drawingContext,
        List<SpeedPoint> points,
        Func<SpeedPoint, double> selector,
        Brush brush,
        double thickness,
        DateTimeOffset start,
        DateTimeOffset latest,
        double maxValue,
        double width,
        double height)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var first = true;
            foreach (var point in points)
            {
                var mapped = new Point(
                    MapX(point.Timestamp, start, latest, width),
                    MapY(selector(point), maxValue, height));
                if (first)
                {
                    context.BeginFigure(mapped, isFilled: false, isClosed: false);
                    first = false;
                }
                else
                {
                    context.LineTo(mapped, isStroked: true, isSmoothJoin: true);
                }
            }
        }

        geometry.Freeze();
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        drawingContext.DrawGeometry(null, pen, geometry);
    }

    private static double MapX(DateTimeOffset timestamp, DateTimeOffset start, DateTimeOffset latest, double width)
    {
        if (latest <= start)
        {
            return width;
        }

        var ratio = (timestamp - start).TotalSeconds / Window.TotalSeconds;
        return Math.Clamp(ratio, 0, 1) * width;
    }

    private static double MapY(double value, double maxValue, double height)
    {
        var ratio = Math.Clamp(value / maxValue, 0, 1);
        return height - (ratio * (height - 4)) - 2;
    }

    private SolidColorBrush FindBrush(string resourceKey, Color fallback)
    {
        if (TryFindResource(resourceKey) is SolidColorBrush brush)
        {
            return brush;
        }

        if (Application.Current?.TryFindResource(resourceKey) is SolidColorBrush appBrush)
        {
            return appBrush;
        }

        var fallbackBrush = new SolidColorBrush(fallback);
        fallbackBrush.Freeze();
        return fallbackBrush;
    }
}
