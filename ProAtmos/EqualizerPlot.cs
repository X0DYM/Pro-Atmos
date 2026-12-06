using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ProAtmos.Direct;

namespace ProAtmos;

public sealed class EqualizerPlot : FrameworkElement
{
    private const double MinHz = 10;
    private const double GainLimit = 24;
    private const double SpectrumFloor = -90;
    private static readonly double[] FrequencyTicks =
        [10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000];
    private static readonly Brush Neutral = ColorBrush("#CCDAD2");
    private static readonly Brush Dark = ColorBrush("#191D1F");
    private static readonly Brush Muted = ColorBrush("#7B8C88");
    private static readonly Brush Accent = ColorBrush("#B2F1CC");
    private static readonly Brush SpectrumColor = ColorBrush("#8ED2F1");
    private static readonly Pen GridLine = FrozenPen(ColorBrush("#333C3D"), 1);
    private static readonly Pen Baseline = FrozenPen(ColorBrush("#647671"), 1);
    private static readonly Pen PlotBorder = FrozenPen(ColorBrush("#4B5154"), 1);
    private static readonly Pen ResponsePen = FrozenPen(Accent, 2);
    private static readonly Pen SecondaryResponsePen = FrozenPen(ColorBrush("#F0D699"), 1.4);
    private static readonly Pen WithoutCorrection = FrozenPen(Muted, 1);
    private static readonly Pen SpectrumPen = FrozenPen(SpectrumColor, 1);
    private static readonly Pen NodePen = FrozenPen(Dark, 1.5);
    private static readonly Pen FocusPen = FrozenPen(Accent, 1);
    private static readonly Typeface PlotTypeface = new("Segoe UI");

    internal readonly record struct BandNode(int Index, int Number, EqBand Band, string? Name = null);

    private EqResponse? response;
    private EqResponse? combined;
    private EqChannel[] channels = [];
    private IReadOnlyList<BandNode> nodes = [];
    private int selected = -1;
    private int rate;
    private bool spectrumVisible;
    private StreamGeometry? spectrum;
    private DrawingGroup? grid;
    private DrawingGroup? curves;
    private DrawingGroup? markers;
    private double outputGainDb;
    private readonly TranslateTransform curveShift = new();

    private double MaxHz => rate > 20 ? Math.Min(20000, rate / 2.0) : 20000;
    private Rect Area => new(47, 21, Math.Max(1, ActualWidth - 94), Math.Max(1, ActualHeight - 47));

    internal void Update(int sampleRate, EqResponse? userResponse, EqResponse? combinedResponse,
        EqChannel[] viewChannels, IReadOnlyList<BandNode> bands, int selectedIndex)
    {
        if (rate != sampleRate)
        {
            rate = sampleRate;
            spectrum = null;
            grid = null;
        }
        response = userResponse;
        combined = combinedResponse;
        channels = viewChannels;
        nodes = bands;
        selected = selectedIndex;
        curves = markers = null;
        InvalidateVisual();
    }

    internal int BandAt(Point point)
    {
        int index = -1;
        double closest = 15 * 15;
        foreach (var node in nodes)
        {
            double distance = (point - NodePoint(node)).LengthSquared;
            if (distance < closest || distance == closest && node.Index == selected)
                (index, closest) = (node.Index, distance);
        }
        return index;
    }

    internal bool InPlot(Point point) => Area.Contains(point);
    internal Vector BandCenterOffset(int index, Point point) =>
        NodePoint(nodes.First(node => node.Index == index)) - point;

    internal void SetOutputGain(double gainDb)
    {
        if (gainDb == outputGainDb)
            return;
        outputGainDb = gainDb;
        curveShift.Y = -Area.Height * outputGainDb / (2 * GainLimit);
        InvalidateVisual();
    }

    internal (double Hz, double Db) ValuesAt(Point point)
    {
        var area = Area;
        double x = Math.Clamp((point.X - area.X) / area.Width, 0, 1);
        double y = Math.Clamp((point.Y - area.Y) / area.Height, 0, 1);
        double upper = rate > 20 ? Math.Min(MaxHz, rate * 0.499) : MaxHz;
        return (Math.Clamp(Math.Round(MinHz * Math.Pow(MaxHz / MinHz, x), 1), MinHz, upper),
            Math.Round((1 - 2 * y) * GainLimit, 1));
    }

    internal void SetSpectrumVisible(bool visible)
    {
        spectrumVisible = visible;
        if (!visible)
            spectrum = null;
        grid = null;
        InvalidateVisual();
    }

    internal void SetSpectrum(ReadOnlySpan<float> dbfs, int sampleRate)
    {
        spectrum = null;
        if (!dbfs.IsEmpty && sampleRate > 0)
        {
            var area = Area;
            int columns = Math.Clamp((int)(area.Width / 3), 40, 260);
            int fftLength = (dbfs.Length - 1) * 2;
            double binsPerHz = fftLength / (double)sampleRate;
            double highest = Math.Min(MaxHz, sampleRate * 0.5);
            double logRange = Math.Log(highest / MinHz);
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool firstPoint = true;
                for (int i = 0; i <= columns; i++)
                {
                    double hz = MinHz * Math.Exp(logRange * i / columns);
                    if (hz * binsPerHz < 1)
                        continue;
                    double previousHz = MinHz * Math.Exp(logRange * (i - 1) / columns);
                    int from = Math.Clamp((int)Math.Ceiling(previousHz * binsPerHz), 1, dbfs.Length - 1);
                    int to = Math.Clamp((int)Math.Floor(hz * binsPerHz), from, dbfs.Length - 1);
                    float peak = dbfs[from];
                    for (int bin = from + 1; bin <= to; bin++)
                        peak = Math.Max(peak, dbfs[bin]);
                    double level = Math.Clamp(peak, SpectrumFloor, 0);
                    var point = new Point(XAt(hz), area.Top + area.Height * level / SpectrumFloor);
                    if (firstPoint)
                    {
                        ctx.BeginFigure(point, false, false);
                        firstPoint = false;
                    }
                    else
                        ctx.LineTo(point, true, false);
                }
            }
            geometry.Freeze();
            spectrum = geometry;
        }
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        grid = curves = markers = null;
        spectrum = null;
        curveShift.Y = -Area.Height * outputGainDb / (2 * GainLimit);
    }

    protected override void OnGotKeyboardFocus(System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.DrawDrawing(grid ??= CreateGrid());
        dc.PushClip(new RectangleGeometry(Area));
        if (spectrum is not null)
            dc.DrawGeometry(null, SpectrumPen, spectrum);
        dc.PushTransform(curveShift);
        dc.DrawDrawing(curves ??= CreateCurves());
        dc.Pop();
        dc.Pop();
        dc.DrawDrawing(markers ??= CreateMarkers());
        if (IsKeyboardFocused && ActualWidth > 2 && ActualHeight > 2)
            dc.DrawRectangle(null, FocusPen, new Rect(1, 1, ActualWidth - 2, ActualHeight - 2));
    }

    private DrawingGroup CreateMarkers()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            BandNode? active = null;
            foreach (var node in nodes)
            {
                if (node.Index == selected)
                    active = node;
                else
                    DrawNode(dc, node);
            }
            if (active is { } selectedNode)
                DrawNode(dc, selectedNode);
        }
        group.Freeze();
        return group;
    }

    private DrawingGroup CreateGrid()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var area = Area;
            dc.DrawRectangle(null, PlotBorder, area);
            DrawLabel(dc, "дБ", 10, 3, Neutral);
            foreach (int db in new[] { -24, -12, 0, 12, 24 })
            {
                double y = YAt(db);
                dc.DrawLine(db == 0 ? Baseline : GridLine, new(area.Left, y), new(area.Right, y));
                DrawLabel(dc, db.ToString("+0;-0;0", CultureInfo.CurrentCulture), 10, y - 7, Neutral);
            }
            foreach (double hz in FrequencyTicks.Where(hz => hz <= MaxHz))
            {
                double x = XAt(hz);
                dc.DrawLine(GridLine, new(x, area.Top), new(x, area.Bottom));
                string frequency = hz < 1000 ? hz.ToString(CultureInfo.CurrentCulture) : $"{hz / 1000:g} к";
                DrawLabel(dc, frequency, x, area.Bottom + 6, Neutral, centered: true);
            }
            DrawLabel(dc, "Гц", area.Right + 19, area.Bottom + 6, Neutral);
            if (spectrumVisible)
            {
                DrawLabel(dc, "дБFS", area.Right + 8, 3, SpectrumColor);
                foreach (int dbfs in new[] { 0, -30, -60, -90 })
                    DrawLabel(dc, $"{dbfs}", area.Right + 8, area.Top + area.Height * dbfs / SpectrumFloor - 7, SpectrumColor);
            }
        }
        group.Freeze();
        return group;
    }

    private DrawingGroup CreateCurves()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            if (response is not null)
            {
                for (int i = 0; i < channels.Length; i++)
                {
                    var pen = i % 2 == 0 ? ResponsePen : SecondaryResponsePen;
                    DrawCurve(dc, response, channels[i], combined is null ? pen : WithoutCorrection);
                    if (combined is not null)
                        DrawCurve(dc, combined, channels[i], pen);
                }
            }
        }
        group.Freeze();
        return group;
    }

    private void DrawCurve(DrawingContext dc, EqResponse model, EqChannel channel, Pen pen)
    {
        const int steps = 280;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var area = Area;
            for (int i = 0; i <= steps; i++)
            {
                double fraction = (double)i / steps;
                double hz = Math.Min(MaxHz, MinHz * Math.Pow(MaxHz / MinHz, fraction));
                double db = Math.Clamp(model.GainAt(hz, channel), -GainLimit - DirectEffectSettings.MaximumDb,
                    GainLimit - DirectEffectSettings.MinimumDb);
                var point = new Point(area.Left + area.Width * fraction, YAt(db));
                if (i == 0)
                    ctx.BeginFigure(point, false, false);
                else
                    ctx.LineTo(point, true, false);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private void DrawNode(DrawingContext dc, BandNode node)
    {
        Point point = NodePoint(node);
        bool active = node.Band.Enabled && (rate == 0 || node.Band.FrequencyHz < rate * 0.5);
        bool isSelected = node.Index == selected;
        double radius = isSelected ? 10 : 8;
        dc.DrawEllipse(isSelected ? Accent : active ? Neutral : Muted, NodePen, point, radius, radius);
        if (node.Name is { } name)
        {
            double below = point.Y + radius + 3;
            double labelY = below + 14 < Area.Bottom ? below : point.Y - radius - 16;
            DrawLabel(dc, name, point.X, labelY, isSelected ? Accent : Neutral, centered: true);
        }
        else
            DrawLabel(dc, $"{node.Number}", point.X, point.Y - 7.5, Dark, centered: true);
    }

    private void DrawLabel(DrawingContext dc, string label, double x, double y, Brush brush, bool centered = false)
    {
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            PlotTypeface, 11, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(centered ? x - text.Width / 2 : x, y));
    }

    private Point NodePoint(BandNode node) => new(XAt(node.Band.FrequencyHz), YAt(node.Band.GainDb));
    private double XAt(double hz) => Area.Left + Area.Width * Math.Log(Math.Clamp(hz, MinHz, MaxHz) / MinHz) /
        Math.Log(MaxHz / MinHz);
    private double YAt(double db) => Area.Top + Area.Height * (1 - db / GainLimit) / 2;

    private static Brush ColorBrush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush color, double width)
    {
        var pen = new Pen(color, width);
        pen.Freeze();
        return pen;
    }
}
