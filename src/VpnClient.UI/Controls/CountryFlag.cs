using System.Globalization;
using System.Windows;
using System.Windows.Media;
using VpnClient.UI.Services;

namespace VpnClient.UI.Controls;

/// <summary>
/// Р РёСЃСѓРµС‚ РєРѕРјРїР°РєС‚РЅС‹Р№ С„Р»Р°Рі СЃС‚СЂР°РЅС‹ (24Г—16) РІРµРєС‚РѕСЂРЅРѕ, Р±РµР· РІРЅРµС€РЅРёС… СЂРµСЃСѓСЂСЃРѕРІ Рё СЌРјРѕРґР·Рё:
/// РІ Windows РЅРµС‚ С†РІРµС‚РЅС‹С… С€СЂРёС„С‚РѕРІС‹С… С„Р»Р°РіРѕРІ, РїРѕСЌС‚РѕРјСѓ РёСЃРїРѕР»СЊР·СѓРµС‚СЃСЏ СѓРїСЂРѕС‰С‘РЅРЅР°СЏ РІРµРєС‚РѕСЂРЅР°СЏ РѕС‚СЂРёСЃРѕРІРєР°.
/// Р”Р»СЏ РЅРµРёР·РІРµСЃС‚РЅС‹С… РєРѕРґРѕРІ РїРѕРєР°Р·С‹РІР°РµС‚СЃСЏ РЅРµР№С‚СЂР°Р»СЊРЅС‹Р№ Р±РµР№РґР¶ СЃ РєРѕРґРѕРј СЃС‚СЂР°РЅС‹.
/// </summary>
public sealed class CountryFlag : FrameworkElement
{
    public static readonly DependencyProperty CountryProperty = DependencyProperty.Register(
        nameof(Country),
        typeof(string),
        typeof(CountryFlag),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double DefaultWidth = 24;
    private const double DefaultHeight = 16;

    private static readonly Typeface CodeTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Dictionary<string, SolidColorBrush> BrushCache = [];
    private static readonly Dictionary<string, Action<DrawingContext, Rect>> Painters = BuildPainters();

    public string? Country
    {
        get => (string?)GetValue(CountryProperty);
        set => SetValue(CountryProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? DefaultWidth : Math.Min(DefaultWidth, availableSize.Width);
        var height = double.IsInfinity(availableSize.Height) ? DefaultHeight : Math.Min(DefaultHeight, availableSize.Height);
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var rect = new Rect(0, 0, ActualWidth, ActualHeight);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        var code = CountryFlags.GetCountryCode(Country);
        var radius = rect.Height * 0.22;
        drawingContext.PushClip(new RectangleGeometry(rect, radius, radius));
        if (code.Length == 2 && Painters.TryGetValue(code, out var painter))
        {
            painter(drawingContext, rect);
        }
        else
        {
            DrawUnknown(drawingContext, rect, code);
        }

        drawingContext.Pop();
        drawingContext.DrawRoundedRectangle(
            null,
            new Pen(Brush("#33000000"), 1),
            new Rect(0.5, 0.5, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1)),
            radius,
            radius);
    }

    private static void DrawUnknown(DrawingContext dc, Rect r, string code)
    {
        Fill(dc, r, "#5B6675");
        var label = code.Length == 2 ? code : "?";
        var fontSize = r.Height * 0.56;
        var text = new FormattedText(
            label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            CodeTypeface,
            fontSize,
            Brush("#FFFFFF"),
            VisualTreeHelper.GetDpi(new DrawingVisual()).PixelsPerDip);
        dc.DrawText(text, new Point((r.Width - text.Width) / 2, (r.Height - text.Height) / 2));
    }

    private static Dictionary<string, Action<DrawingContext, Rect>> BuildPainters() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["DE"] = (dc, r) => Horizontal(dc, r, "#000000", "#DD0000", "#FFCE00"),
        ["NL"] = (dc, r) => Horizontal(dc, r, "#AE1C28", "#FFFFFF", "#21468B"),
        ["US"] = PaintUs,
        ["GB"] = PaintUnionJack,
        ["FR"] = (dc, r) => Vertical(dc, r, "#0055A4", "#FFFFFF", "#EF4135"),
        ["FI"] = (dc, r) => Nordic(dc, r, "#FFFFFF", "#003580"),
        ["SE"] = (dc, r) => Nordic(dc, r, "#006AA7", "#FECC00"),
        ["NO"] = PaintNorway,
        ["DK"] = (dc, r) => Nordic(dc, r, "#C60C30", "#FFFFFF"),
        ["IS"] = PaintIceland,
        ["CH"] = PaintSwiss,
        ["AT"] = (dc, r) => Horizontal(dc, r, "#ED2939", "#FFFFFF", "#ED2939"),
        ["PL"] = (dc, r) => Horizontal(dc, r, "#FFFFFF", "#DC143C"),
        ["CZ"] = PaintCzechia,
        ["RO"] = (dc, r) => Vertical(dc, r, "#002B7F", "#FCD116", "#CE1126"),
        ["TR"] = PaintTurkey,
        ["JP"] = PaintJapan,
        ["SG"] = PaintSingapore,
        ["HK"] = PaintHongKong,
        ["KR"] = PaintKorea,
        ["CA"] = PaintCanada,
        ["BR"] = PaintBrazil,
        ["AU"] = PaintAustralia,
        ["IN"] = PaintIndia,
        ["IT"] = (dc, r) => Vertical(dc, r, "#009246", "#FFFFFF", "#CE2B37"),
        ["ES"] = (dc, r) => HorizontalWeighted(dc, r, ("#AA151B", 1), ("#F1BF00", 2), ("#AA151B", 1)),
        ["PT"] = PaintPortugal,
        ["IE"] = (dc, r) => Vertical(dc, r, "#169B62", "#FFFFFF", "#FF883E"),
        ["BE"] = (dc, r) => Vertical(dc, r, "#000000", "#FDDA24", "#EF3340"),
        ["LU"] = (dc, r) => Horizontal(dc, r, "#EF3340", "#FFFFFF", "#00A2E1"),
        ["EE"] = (dc, r) => Horizontal(dc, r, "#0072CE", "#000000", "#FFFFFF"),
        ["LV"] = (dc, r) => HorizontalWeighted(dc, r, ("#9E3039", 2), ("#FFFFFF", 1), ("#9E3039", 2)),
        ["LT"] = (dc, r) => Horizontal(dc, r, "#FDB913", "#006A44", "#C1272D"),
        ["UA"] = (dc, r) => Horizontal(dc, r, "#0057B7", "#FFD700"),
        ["KZ"] = PaintKazakhstan,
        ["AE"] = PaintUae,
        ["IL"] = PaintIsrael,
        ["MX"] = PaintMexico,
        ["AR"] = PaintArgentina,
        ["ZA"] = PaintSouthAfrica,
        ["MD"] = PaintMoldova,
        ["RS"] = PaintSerbia,
        ["BG"] = (dc, r) => Horizontal(dc, r, "#FFFFFF", "#00966E", "#D62612"),
        ["HU"] = (dc, r) => Horizontal(dc, r, "#CE2939", "#FFFFFF", "#477050"),
        ["SK"] = PaintSlovakia,
        ["GR"] = PaintGreece,
        ["CY"] = PaintCyprus,
        ["CN"] = PaintChina,
        ["ID"] = (dc, r) => Horizontal(dc, r, "#CE1126", "#FFFFFF"),
        ["MY"] = PaintMalaysia,
        ["TH"] = (dc, r) => HorizontalWeighted(dc, r, ("#A51931", 1), ("#F4F5F8", 1), ("#2D2A4A", 2), ("#F4F5F8", 1), ("#A51931", 1)),
        ["VN"] = PaintVietnam,
        ["PH"] = PaintPhilippines,
        ["NZ"] = PaintNewZealand,
        ["CL"] = PaintChile,
        ["CO"] = (dc, r) => HorizontalWeighted(dc, r, ("#FCD116", 2), ("#003893", 1), ("#CE1126", 1)),
        ["SA"] = PaintSaudiArabia,
        ["EG"] = PaintEgypt,
        ["NG"] = (dc, r) => Vertical(dc, r, "#008751", "#FFFFFF", "#008751"),
        ["KE"] = PaintKenya,
    };

    private static void Horizontal(DrawingContext dc, Rect r, params string[] colors)
    {
        var stripe = r.Height / colors.Length;
        for (var i = 0; i < colors.Length; i++)
        {
            Fill(dc, new Rect(r.X, r.Y + (i * stripe), r.Width, stripe + 0.5), colors[i]);
        }
    }

    private static void HorizontalWeighted(DrawingContext dc, Rect r, params (string Color, double Weight)[] stripes)
    {
        var total = stripes.Sum(static s => s.Weight);
        var y = r.Y;
        foreach (var (color, weight) in stripes)
        {
            var height = r.Height * weight / total;
            Fill(dc, new Rect(r.X, y, r.Width, height + 0.5), color);
            y += height;
        }
    }

    private static void Vertical(DrawingContext dc, Rect r, params string[] colors)
    {
        var stripe = r.Width / colors.Length;
        for (var i = 0; i < colors.Length; i++)
        {
            Fill(dc, new Rect(r.X + (i * stripe), r.Y, stripe + 0.5, r.Height), colors[i]);
        }
    }

    private static void VerticalWeighted(DrawingContext dc, Rect r, params (string Color, double Weight)[] stripes)
    {
        var total = stripes.Sum(static s => s.Weight);
        var x = r.X;
        foreach (var (color, weight) in stripes)
        {
            var width = r.Width * weight / total;
            Fill(dc, new Rect(x, r.Y, width + 0.5, r.Height), color);
            x += width;
        }
    }

    private static void Nordic(DrawingContext dc, Rect r, string background, string crossColor)
    {
        Fill(dc, r, background);
        var crossX = r.X + (r.Width * 0.36);
        var bar = r.Height * 0.22;
        Fill(dc, new Rect(crossX - (bar / 2), r.Y, bar, r.Height), crossColor);
        Fill(dc, new Rect(r.X, r.Y + ((r.Height - bar) / 2), r.Width, bar), crossColor);
    }

    private static void PaintUs(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#FFFFFF");
        var stripe = r.Height / 13;
        for (var i = 0; i < 13; i += 2)
        {
            Fill(dc, new Rect(r.X, r.Y + (i * stripe), r.Width, stripe + 0.5), "#B22234");
        }

        Fill(dc, new Rect(r.X, r.Y, r.Width * 0.42, stripe * 7), "#3C3B6E");
    }

    private static void PaintUnionJack(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#012169");
        var white = PenFor("#FFFFFF", r.Height * 0.20);
        var red = PenFor("#C8102E", r.Height * 0.08);
        dc.DrawLine(white, new Point(r.Left, r.Top), new Point(r.Right, r.Bottom));
        dc.DrawLine(white, new Point(r.Right, r.Top), new Point(r.Left, r.Bottom));
        dc.DrawLine(red, new Point(r.Left, r.Top), new Point(r.Right, r.Bottom));
        dc.DrawLine(red, new Point(r.Right, r.Top), new Point(r.Left, r.Bottom));
        CrossBars(dc, r, r.Height * 0.30, r.Height * 0.18, "#FFFFFF");
        CrossBars(dc, r, r.Height * 0.18, r.Height * 0.10, "#C8102E");
    }

    private static void PaintNorway(DrawingContext dc, Rect r)
    {
        Nordic(dc, r, "#BA0C2F", "#FFFFFF");
        var crossX = r.X + (r.Width * 0.36);
        var bar = r.Height * 0.10;
        Fill(dc, new Rect(crossX - (bar / 2), r.Y, bar, r.Height), "#00205B");
        Fill(dc, new Rect(r.X, r.Y + ((r.Height - bar) / 2), r.Width, bar), "#00205B");
    }

    private static void PaintIceland(DrawingContext dc, Rect r)
    {
        Nordic(dc, r, "#02529C", "#FFFFFF");
        var crossX = r.X + (r.Width * 0.36);
        var bar = r.Height * 0.10;
        Fill(dc, new Rect(crossX - (bar / 2), r.Y, bar, r.Height), "#DC1E35");
        Fill(dc, new Rect(r.X, r.Y + ((r.Height - bar) / 2), r.Width, bar), "#DC1E35");
    }

    private static void PaintSwiss(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#DA291C");
        var arm = r.Height * 0.20;
        var length = r.Height * 0.62;
        Fill(dc, new Rect(r.X + ((r.Width - arm) / 2), r.Y + ((r.Height - length) / 2), arm, length), "#FFFFFF");
        Fill(dc, new Rect(r.X + ((r.Width - length) / 2), r.Y + ((r.Height - arm) / 2), length, arm), "#FFFFFF");
    }

    private static void PaintCzechia(DrawingContext dc, Rect r)
    {
        Fill(dc, new Rect(r.X, r.Y, r.Width, r.Height / 2), "#FFFFFF");
        Fill(dc, new Rect(r.X, r.Y + (r.Height / 2), r.Width, r.Height / 2), "#D7141A");
        Polygon(dc, "#11457E", (r.X, r.Y), (r.X + (r.Width * 0.5), r.Y + (r.Height / 2)), (r.X, r.Bottom));
    }

    private static void PaintTurkey(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#E30A17");
        var radius = r.Height * 0.28;
        var cx = r.X + (r.Width * 0.40);
        var cy = r.Y + (r.Height / 2);
        dc.DrawEllipse(Brush("#FFFFFF"), null, new Point(cx, cy), radius, radius);
        dc.DrawEllipse(Brush("#E30A17"), null, new Point(cx + (radius * 0.32), cy), radius * 0.8, radius * 0.8);
        Star(dc, r.X + (r.Width * 0.58), cy, radius * 0.45, radius * 0.18, "#FFFFFF");
    }

    private static void PaintJapan(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#FFFFFF");
        var radius = r.Height * 0.30;
        dc.DrawEllipse(Brush("#BC002D"), null, new Point(r.X + (r.Width / 2), r.Y + (r.Height / 2)), radius, radius);
    }

    private static void PaintSingapore(DrawingContext dc, Rect r)
    {
        Fill(dc, new Rect(r.X, r.Y, r.Width, r.Height / 2), "#EF3340");
        Fill(dc, new Rect(r.X, r.Y + (r.Height / 2), r.Width, r.Height / 2), "#FFFFFF");
        var radius = r.Height * 0.17;
        var cx = r.X + (r.Width * 0.22);
        var cy = r.Y + (r.Height * 0.25);
        dc.DrawEllipse(Brush("#FFFFFF"), null, new Point(cx, cy), radius, radius);
        dc.DrawEllipse(Brush("#EF3340"), null, new Point(cx + (radius * 0.32), cy), radius * 0.82, radius * 0.82);
        Star(dc, cx + (radius * 0.85), cy, radius * 0.32, radius * 0.13, "#FFFFFF");
    }

    private static void PaintHongKong(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#DE2910");
        var cx = r.X + (r.Width * 0.5);
        var cy = r.Y + (r.Height * 0.5);
        var radius = r.Height * 0.26;
        for (var i = 0; i < 5; i++)
        {
            var angle = (Math.PI * 2 * i / 5) - (Math.PI / 2);
            dc.DrawEllipse(
                Brush("#FFFFFF"),
                null,
                new Point(cx + (Math.Cos(angle) * radius * 0.6), cy + (Math.Sin(angle) * radius * 0.6)),
                radius * 0.55,
                radius * 0.32);
        }

        dc.DrawEllipse(Brush("#DE2910"), null, new Point(cx, cy), radius * 0.22, radius * 0.22);
    }

    private static void PaintKorea(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#FFFFFF");
        var radius = r.Height * 0.26;
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height / 2);
        dc.PushClip(new RectangleGeometry(new Rect(cx - radius, cy - radius, radius * 2, radius)));
        dc.DrawEllipse(Brush("#CD2E3A"), null, new Point(cx, cy), radius, radius);
        dc.Pop();
        dc.PushClip(new RectangleGeometry(new Rect(cx - radius, cy, radius * 2, radius)));
        dc.DrawEllipse(Brush("#0047A0"), null, new Point(cx, cy), radius, radius);
        dc.Pop();
        var mark = r.Height * 0.07;
        Fill(dc, new Rect(r.X + (r.Width * 0.12), r.Y + (r.Height * 0.22), mark * 2.2, mark), "#1D1D1B");
        Fill(dc, new Rect(r.X + (r.Width * 0.74), r.Y + (r.Height * 0.22), mark * 2.2, mark), "#1D1D1B");
        Fill(dc, new Rect(r.X + (r.Width * 0.12), r.Y + (r.Height * 0.68), mark * 2.2, mark), "#1D1D1B");
        Fill(dc, new Rect(r.X + (r.Width * 0.74), r.Y + (r.Height * 0.68), mark * 2.2, mark), "#1D1D1B");
    }

    private static void PaintCanada(DrawingContext dc, Rect r)
    {
        VerticalWeighted(dc, r, ("#D80621", 1), ("#FFFFFF", 2), ("#D80621", 1));
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height * 0.48);
        var h = r.Height * 0.42;
        var w = h * 0.9;
        (double X, double Y)[] leaf =
        [
            (0.00, -1.00), (-0.18, -0.62), (-0.45, -0.72), (-0.36, -0.34), (-0.72, -0.38),
            (-0.52, -0.08), (-0.78, 0.16), (-0.34, 0.24), (-0.28, 0.42), (-0.12, 0.28),
            (-0.10, 0.82), (0.00, 0.62), (0.10, 0.82), (0.12, 0.28), (0.28, 0.42),
            (0.34, 0.24), (0.78, 0.16), (0.52, -0.08), (0.72, -0.38), (0.36, -0.34),
            (0.45, -0.72), (0.18, -0.62),
        ];
        var points = leaf.Select(p => (cx + (p.X * w), cy + (p.Y * h))).ToArray();
        Polygon(dc, "#D80621", points);
    }

    private static void PaintBrazil(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#009C3B");
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height / 2);
        Polygon(dc, "#FFDF00", (cx, r.Y + (r.Height * 0.12)), (r.X + (r.Width * 0.88), cy), (cx, r.Bottom - (r.Height * 0.12)), (r.X + (r.Width * 0.12), cy));
        dc.DrawEllipse(Brush("#002776"), null, new Point(cx, cy), r.Height * 0.22, r.Height * 0.22);
        dc.DrawLine(new Pen(Brush("#FFFFFF"), Math.Max(1, r.Height * 0.05)), new Point(cx - (r.Width * 0.13), cy - (r.Height * 0.03)), new Point(cx + (r.Width * 0.13), cy + (r.Height * 0.03)));
    }

    private static void PaintAustralia(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#012169");
        var canton = new Rect(r.X, r.Y, r.Width * 0.5, r.Height * 0.5);
        dc.PushClip(new RectangleGeometry(canton));
        PaintUnionJack(dc, canton);
        dc.Pop();
        Star(dc, r.X + (r.Width * 0.25), r.Y + (r.Height * 0.75), r.Height * 0.12, r.Height * 0.05, "#FFFFFF");
        Star(dc, r.X + (r.Width * 0.72), r.Y + (r.Height * 0.25), r.Height * 0.10, r.Height * 0.04, "#FFFFFF");
        Star(dc, r.X + (r.Width * 0.82), r.Y + (r.Height * 0.48), r.Height * 0.09, r.Height * 0.04, "#FFFFFF");
        Star(dc, r.X + (r.Width * 0.68), r.Y + (r.Height * 0.68), r.Height * 0.09, r.Height * 0.04, "#FFFFFF");
        Star(dc, r.X + (r.Width * 0.82), r.Y + (r.Height * 0.78), r.Height * 0.09, r.Height * 0.04, "#FFFFFF");
    }

    private static void PaintIndia(DrawingContext dc, Rect r)
    {
        Horizontal(dc, r, "#FF9933", "#FFFFFF", "#138808");
        var radius = r.Height * 0.15;
        var center = new Point(r.X + (r.Width / 2), r.Y + (r.Height / 2));
        dc.DrawEllipse(null, new Pen(Brush("#000080"), Math.Max(1, r.Height * 0.05)), center, radius, radius);
        dc.DrawEllipse(Brush("#000080"), null, center, radius * 0.22, radius * 0.22);
    }

    private static void PaintPortugal(DrawingContext dc, Rect r)
    {
        VerticalWeighted(dc, r, ("#046A38", 2), ("#DA291C", 3));
        var cx = r.X + (r.Width * 0.4);
        var cy = r.Y + (r.Height / 2);
        var radius = r.Height * 0.22;
        dc.DrawEllipse(Brush("#FFE900"), null, new Point(cx, cy), radius, radius);
        dc.DrawEllipse(Brush("#DA291C"), null, new Point(cx, cy), radius * 0.55, radius * 0.55);
        dc.DrawEllipse(Brush("#FFFFFF"), null, new Point(cx, cy), radius * 0.3, radius * 0.3);
    }

    private static void PaintKazakhstan(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#00AFCA");
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height * 0.42);
        var radius = r.Height * 0.18;
        dc.DrawEllipse(Brush("#FEC50C"), null, new Point(cx, cy), radius, radius);
        for (var i = 0; i < 16; i++)
        {
            var angle = Math.PI * 2 * i / 16;
            dc.DrawLine(
                new Pen(Brush("#FEC50C"), Math.Max(0.8, r.Height * 0.035)),
                new Point(cx + (Math.Cos(angle) * radius * 1.25), cy + (Math.Sin(angle) * radius * 1.25)),
                new Point(cx + (Math.Cos(angle) * radius * 1.8), cy + (Math.Sin(angle) * radius * 1.8)));
        }

        Fill(dc, new Rect(r.X + (r.Width * 0.24), r.Y + (r.Height * 0.74), r.Width * 0.52, Math.Max(1, r.Height * 0.06)), "#FEC50C");
    }

    private static void PaintUae(DrawingContext dc, Rect r)
    {
        var left = r.Width * 0.25;
        Fill(dc, new Rect(r.X, r.Y, left, r.Height), "#EF3340");
        var rest = new Rect(r.X + left, r.Y, r.Width - left, r.Height);
        Horizontal(dc, rest, "#00732F", "#FFFFFF", "#000000");
    }

    private static void PaintIsrael(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#FFFFFF");
        var stripe = r.Height * 0.14;
        Fill(dc, new Rect(r.X, r.Y + (r.Height * 0.10), r.Width, stripe), "#0038B8");
        Fill(dc, new Rect(r.X, r.Bottom - (r.Height * 0.10) - stripe, r.Width, stripe), "#0038B8");
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height / 2);
        var size = r.Height * 0.26;
        var pen = new Pen(Brush("#0038B8"), Math.Max(0.9, r.Height * 0.05));
        DrawTriangleOutline(dc, pen, cx, cy - (size * 0.55), size);
        DrawTriangleOutline(dc, pen, cx, cy + (size * 0.55), -size);
    }

    private static void DrawTriangleOutline(DrawingContext dc, Pen pen, double cx, double cy, double radius)
    {
        var points = new Point[3];
        for (var i = 0; i < 3; i++)
        {
            var angle = (Math.PI * 2 * i / 3) - (Math.PI / 2);
            points[i] = new Point(cx + (Math.Cos(angle) * radius), cy + (Math.Sin(angle) * radius));
        }

        dc.DrawLine(pen, points[0], points[1]);
        dc.DrawLine(pen, points[1], points[2]);
        dc.DrawLine(pen, points[2], points[0]);
    }

    private static void PaintMexico(DrawingContext dc, Rect r)
    {
        Vertical(dc, r, "#006847", "#FFFFFF", "#CE1126");
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height / 2);
        dc.DrawEllipse(Brush("#8C5A2B"), null, new Point(cx, cy + (r.Height * 0.04)), r.Height * 0.10, r.Height * 0.12);
        dc.DrawEllipse(Brush("#2E7D32"), null, new Point(cx - (r.Height * 0.07), cy - (r.Height * 0.06)), r.Height * 0.07, r.Height * 0.05);
    }

    private static void PaintArgentina(DrawingContext dc, Rect r)
    {
        Horizontal(dc, r, "#74ACDF", "#FFFFFF", "#74ACDF");
        dc.DrawEllipse(Brush("#F6B40E"), null, new Point(r.X + (r.Width / 2), r.Y + (r.Height / 2)), r.Height * 0.13, r.Height * 0.13);
    }

    private static void PaintSouthAfrica(DrawingContext dc, Rect r)
    {
        Fill(dc, new Rect(r.X, r.Y, r.Width, r.Height / 2), "#DE3831");
        Fill(dc, new Rect(r.X, r.Y + (r.Height / 2), r.Width, r.Height / 2), "#002395");
        Polygon(dc, "#000000", (r.X, r.Y), (r.X + (r.Width * 0.35), r.Y), (r.X + (r.Width * 0.42), r.Y + (r.Height * 0.36)), (r.X, r.Y + (r.Height * 0.36)));
        Polygon(dc, "#FFB612", (r.X, r.Y + (r.Height * 0.36)), (r.X + (r.Width * 0.44), r.Y + (r.Height * 0.36)), (r.X + (r.Width * 0.30), r.Y + (r.Height / 2)), (r.X + (r.Width * 0.44), r.Bottom - (r.Height * 0.36)), (r.X, r.Bottom - (r.Height * 0.36)));
        Polygon(dc, "#007749", (r.X + (r.Width * 0.02), r.Y + (r.Height * 0.30)), (r.X + (r.Width * 0.44), r.Y + (r.Height * 0.30)), (r.X + (r.Width * 0.30), r.Y + (r.Height / 2)), (r.X + (r.Width * 0.44), r.Bottom - (r.Height * 0.30)), (r.X + (r.Width * 0.02), r.Bottom - (r.Height * 0.30)));
        Polygon(dc, "#FFFFFF", (r.X, r.Y + (r.Height * 0.28)), (r.X + (r.Width * 0.41), r.Y + (r.Height * 0.28)), (r.X + (r.Width * 0.24), r.Y + (r.Height / 2)), (r.X + (r.Width * 0.41), r.Bottom - (r.Height * 0.28)), (r.X, r.Bottom - (r.Height * 0.28)));
    }

    private static void PaintMoldova(DrawingContext dc, Rect r)
    {
        Vertical(dc, r, "#0046AE", "#FFD200", "#C3151B");
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height / 2);
        dc.DrawEllipse(Brush("#7A4A1E"), null, new Point(cx, cy), r.Height * 0.09, r.Height * 0.12);
        dc.DrawEllipse(Brush("#2E7D32"), null, new Point(cx - (r.Height * 0.07), cy + (r.Height * 0.04)), r.Height * 0.07, r.Height * 0.05);
    }

    private static void PaintSerbia(DrawingContext dc, Rect r)
    {
        Horizontal(dc, r, "#C6363C", "#0C4076", "#FFFFFF");
        dc.DrawEllipse(Brush("#C6363C"), null, new Point(r.X + (r.Width * 0.35), r.Y + (r.Height * 0.52)), r.Height * 0.13, r.Height * 0.16);
        dc.DrawEllipse(Brush("#FFFFFF"), null, new Point(r.X + (r.Width * 0.35), r.Y + (r.Height * 0.52)), r.Height * 0.07, r.Height * 0.10);
    }

    private static void PaintSlovakia(DrawingContext dc, Rect r)
    {
        Horizontal(dc, r, "#FFFFFF", "#0B4EA2", "#EE1C25");
        var cx = r.X + (r.Width * 0.38);
        var cy = r.Y + (r.Height * 0.40);
        dc.DrawEllipse(Brush("#EE1C25"), null, new Point(cx - (r.Height * 0.10), cy), r.Height * 0.11, r.Height * 0.13);
        dc.DrawEllipse(Brush("#0B4EA2"), null, new Point(cx + (r.Height * 0.10), cy), r.Height * 0.11, r.Height * 0.13);
        dc.DrawEllipse(Brush("#FFFFFF"), null, new Point(cx, cy + (r.Height * 0.08)), r.Height * 0.12, r.Height * 0.13);
        dc.DrawEllipse(Brush("#EE1C25"), null, new Point(cx, cy + (r.Height * 0.08)), r.Height * 0.05, r.Height * 0.07);
    }

    private static void PaintGreece(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#FFFFFF");
        var stripe = r.Height / 9;
        for (var i = 0; i < 9; i += 2)
        {
            Fill(dc, new Rect(r.X, r.Y + (i * stripe), r.Width, stripe + 0.5), "#0D5EAF");
        }

        var canton = new Rect(r.X, r.Y, r.Width * 0.37, stripe * 5);
        Fill(dc, canton, "#0D5EAF");
        CrossBars(dc, canton, canton.Height * 0.22, canton.Height * 0.22, "#FFFFFF");
    }

    private static void PaintCyprus(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#FFFFFF");
        dc.DrawEllipse(Brush("#D57800"), null, new Point(r.X + (r.Width * 0.50), r.Y + (r.Height * 0.52)), r.Height * 0.22, r.Height * 0.12);
        dc.DrawEllipse(Brush("#4E5B31"), null, new Point(r.X + (r.Width * 0.46), r.Y + (r.Height * 0.80)), r.Height * 0.16, r.Height * 0.04);
    }

    private static void PaintChina(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#EE1C25");
        Star(dc, r.X + (r.Width * 0.24), r.Y + (r.Height * 0.30), r.Height * 0.19, r.Height * 0.08, "#FFFF00");
        Star(dc, r.X + (r.Width * 0.44), r.Y + (r.Height * 0.12), r.Height * 0.07, r.Height * 0.03, "#FFFF00");
        Star(dc, r.X + (r.Width * 0.52), r.Y + (r.Height * 0.26), r.Height * 0.07, r.Height * 0.03, "#FFFF00");
        Star(dc, r.X + (r.Width * 0.52), r.Y + (r.Height * 0.46), r.Height * 0.07, r.Height * 0.03, "#FFFF00");
        Star(dc, r.X + (r.Width * 0.44), r.Y + (r.Height * 0.62), r.Height * 0.07, r.Height * 0.03, "#FFFF00");
    }

    private static void PaintMalaysia(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#FFFFFF");
        var stripe = r.Height / 14;
        for (var i = 0; i < 14; i += 2)
        {
            Fill(dc, new Rect(r.X, r.Y + (i * stripe), r.Width, stripe + 0.5), "#CC0001");
        }

        var canton = new Rect(r.X, r.Y, r.Width * 0.5, stripe * 8);
        Fill(dc, canton, "#010066");
        var radius = canton.Height * 0.30;
        var cx = canton.X + (canton.Width * 0.40);
        var cy = canton.Y + (canton.Height * 0.5);
        dc.DrawEllipse(Brush("#FFCC00"), null, new Point(cx, cy), radius, radius);
        dc.DrawEllipse(Brush("#010066"), null, new Point(cx + (radius * 0.32), cy), radius * 0.82, radius * 0.82);
        Star(dc, cx + (radius * 0.95), cy, radius * 0.45, radius * 0.18, "#FFCC00");
    }

    private static void PaintVietnam(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#DA251D");
        Star(dc, r.X + (r.Width / 2), r.Y + (r.Height / 2), r.Height * 0.30, r.Height * 0.12, "#FFFF00");
    }

    private static void PaintPhilippines(DrawingContext dc, Rect r)
    {
        Fill(dc, new Rect(r.X, r.Y, r.Width, r.Height / 2), "#0038A8");
        Fill(dc, new Rect(r.X, r.Y + (r.Height / 2), r.Width, r.Height / 2), "#CE1126");
        Polygon(dc, "#FFFFFF", (r.X, r.Y), (r.X + (r.Width * 0.42), r.Y + (r.Height / 2)), (r.X, r.Bottom));
        dc.DrawEllipse(Brush("#FCD116"), null, new Point(r.X + (r.Width * 0.15), r.Y + (r.Height / 2)), r.Height * 0.10, r.Height * 0.10);
    }

    private static void PaintNewZealand(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#012169");
        var canton = new Rect(r.X, r.Y, r.Width * 0.5, r.Height * 0.5);
        dc.PushClip(new RectangleGeometry(canton));
        PaintUnionJack(dc, canton);
        dc.Pop();
        Star(dc, r.X + (r.Width * 0.74), r.Y + (r.Height * 0.24), r.Height * 0.09, r.Height * 0.04, "#CC142B");
        Star(dc, r.X + (r.Width * 0.84), r.Y + (r.Height * 0.46), r.Height * 0.09, r.Height * 0.04, "#CC142B");
        Star(dc, r.X + (r.Width * 0.68), r.Y + (r.Height * 0.62), r.Height * 0.09, r.Height * 0.04, "#CC142B");
        Star(dc, r.X + (r.Width * 0.78), r.Y + (r.Height * 0.80), r.Height * 0.09, r.Height * 0.04, "#CC142B");
    }

    private static void PaintChile(DrawingContext dc, Rect r)
    {
        Fill(dc, new Rect(r.X, r.Y, r.Width, r.Height / 2), "#FFFFFF");
        Fill(dc, new Rect(r.X, r.Y + (r.Height / 2), r.Width, r.Height / 2), "#D52B1E");
        var canton = new Rect(r.X, r.Y, r.Width * 0.36, r.Height / 2);
        Fill(dc, canton, "#0039A6");
        Star(dc, canton.X + (canton.Width / 2), canton.Y + (canton.Height / 2), canton.Height * 0.30, canton.Height * 0.12, "#FFFFFF");
    }

    private static void PaintSaudiArabia(DrawingContext dc, Rect r)
    {
        Fill(dc, r, "#006C35");
        var bar = Math.Max(1, r.Height * 0.07);
        Fill(dc, new Rect(r.X + (r.Width * 0.22), r.Y + (r.Height * 0.40), r.Width * 0.56, bar), "#FFFFFF");
        Fill(dc, new Rect(r.X + (r.Width * 0.30), r.Y + (r.Height * 0.24), r.Width * 0.40, bar), "#FFFFFF");
        Fill(dc, new Rect(r.X + (r.Width * 0.34), r.Y + (r.Height * 0.62), r.Width * 0.20, bar), "#FFFFFF");
        Fill(dc, new Rect(r.X + (r.Width * 0.38), r.Y + (r.Height * 0.74), r.Width * 0.30, bar), "#FFFFFF");
    }

    private static void PaintEgypt(DrawingContext dc, Rect r)
    {
        Horizontal(dc, r, "#CE1126", "#FFFFFF", "#000000");
        dc.DrawEllipse(Brush("#C09300"), null, new Point(r.X + (r.Width / 2), r.Y + (r.Height / 2)), r.Height * 0.10, r.Height * 0.12);
    }

    private static void PaintKenya(DrawingContext dc, Rect r)
    {
        HorizontalWeighted(dc, r, ("#000000", 3), ("#FFFFFF", 0.6), ("#BB0000", 3), ("#FFFFFF", 0.6), ("#006600", 3));
        var cx = r.X + (r.Width / 2);
        var cy = r.Y + (r.Height / 2);
        dc.DrawEllipse(Brush("#BB0000"), null, new Point(cx, cy), r.Height * 0.11, r.Height * 0.20);
        dc.DrawEllipse(Brush("#FFFFFF"), new Pen(Brush("#000000"), Math.Max(0.8, r.Height * 0.04)), new Point(cx, cy), r.Height * 0.07, r.Height * 0.14);
    }

    private static void CrossBars(DrawingContext dc, Rect r, double thickness, double length, string color)
    {
        Fill(dc, new Rect(r.X + ((r.Width - thickness) / 2), r.Y + ((r.Height - length) / 2), thickness, length), color);
        Fill(dc, new Rect(r.X + ((r.Width - length) / 2), r.Y + ((r.Height - thickness) / 2), length, thickness), color);
    }

    private static void Star(DrawingContext dc, double cx, double cy, double outer, double inner, string color)
    {
        var points = new (double X, double Y)[10];
        for (var i = 0; i < 10; i++)
        {
            var radius = i % 2 == 0 ? outer : inner;
            var angle = (Math.PI * 2 * i / 10) - (Math.PI / 2);
            points[i] = (cx + (Math.Cos(angle) * radius), cy + (Math.Sin(angle) * radius));
        }

        Polygon(dc, color, points);
    }

    private static void Polygon(DrawingContext dc, string color, params (double X, double Y)[] points)
    {
        if (points.Length < 3)
        {
            return;
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(points[0].X, points[0].Y), true, true);
            for (var i = 1; i < points.Length; i++)
            {
                context.LineTo(new Point(points[i].X, points[i].Y), true, false);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(Brush(color), null, geometry);
    }

    private static Pen PenFor(string color, double thickness) => new(Brush(color), thickness);

    private static void Fill(DrawingContext dc, Rect rect, string color) => dc.DrawRectangle(Brush(color), null, rect);

    private static SolidColorBrush Brush(string hex)
    {
        if (BrushCache.TryGetValue(hex, out var cached))
        {
            return cached;
        }

        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        BrushCache[hex] = brush;
        return brush;
    }
}

