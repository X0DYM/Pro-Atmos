using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;
using VectorPath = Avalonia.Controls.Shapes.Path;

namespace ProAtmos.Desktop;

internal sealed class EqualizerGraph : Control
{
    private const double GainLimit = 24;
    private const double MaxZoom = 16;
    private static readonly double[] TicksHz = [10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000];
    private static readonly double[] CompactTicks = [20, 100, 500, 1000, 5000, 20000];
    private static readonly double[] ZoomTicks = new double[] { 10, 12.5, 16, 20, 25, 31.5, 40, 50, 63, 80 }
        .SelectMany(hz => new[] { hz, hz * 10, hz * 100, hz * 1000 }).Order().ToArray();
    private static readonly double[] DetailTicks = Enumerable.Range(10, 90)
        .SelectMany(i => new double[] { i, i * 10, i * 100, i * 1000 }).Order().ToArray();
    private static readonly IBrush Surface = Brush.Parse("#081523");
    private static readonly IBrush Ink = Brush.Parse("#EAF4FA");
    private static readonly IBrush Label = Brush.Parse("#A8BECD");
    private static readonly IBrush Mint = Brush.Parse("#53E2CF");
    private static readonly IBrush Gold = Brush.Parse("#FFC681");
    private static readonly IBrush SpectrumInk = Brush.Parse("#85B6E3");
    private static readonly Pen GridLine = new(Brush.Parse("#233B4F"), 1);
    private static readonly Pen ZeroLine = new(Brush.Parse("#738FA4"), 1);
    private static readonly Pen MainCurve = new(Mint, 2);
    private static readonly IBrush Area = Brush.Parse("#2653E2CF");
    private static readonly Pen AlternateCurve = new(Gold, 1.5);
    private static readonly Pen UncorrectedCurve = new(Label, 1);
    private static readonly Pen MarkerEdge = new(Surface, 1.5);
    private static readonly Pen FocusRing = new(Mint, 1);
    private static readonly Pen SpectrumLine = new(SpectrumInk, 1);

    private readonly Dictionary<(string, IBrush), FormattedText> labels = [];
    private readonly List<(StreamGeometry Geometry, Pen Pen)> curves = [];
    private readonly MenuItem insert;
    private readonly ContextMenu editorMenu;
    private StreamGeometry? area;
    private bool compact;
    private double gainRange = GainLimit;
    private double viewStart;
    private double panStart;
    private double fullLogRange = Math.Log(2000);
    private DirectEffectSettings settings = new(Spatial: false);
    private EqBand[] bands = [];
    private EqChannel channel;
    private int channelMask;
    private bool includeCorrection;
    private int rate;
    private int selected = -1;
    private Size curveSize;
    private bool curveDirty = true;
    private double[] samplesHz = [], baseLevels = [], correctionLevels = [], tunedLevels = [];
    private float[] spectrumBins = [];
    private int spectrumRate;
    private Size spectrumSize;
    private StreamGeometry? spectrum;
    private (double Hz, double Db)? contextBand;
    private IPointer? dragPointer;
    private int dragged = -1;
    private Point pressedAt;
    private Vector dragOffset;
    private EqBand? preview;

    internal event Action<int>? BandSelected;
    internal event Action<double, double>? BandAdded;
    internal event Action<int, double, double>? BandMoved;
    internal event Action<int, double>? QualityAdjusted;
    internal event Action? DeleteRequested;
    internal event Action? AddDefaultRequested;
    internal event Action? ZoomChanged;

    public bool IsCompact
    {
        get => compact;
        set
        {
            if (value == compact) return;
            CancelDrag();
            compact = value;
            Focusable = !value;
            MinHeight = value ? 90 : 145;
            ContextMenu = value ? null : editorMenu;
            if (value) SetSpectrum([], 0);
            ResetZoom();
            RefreshLabels();
            ResetRange();
        }
    }

    internal double ZoomFactor { get; private set; } = 1;
    internal bool CanZoomIn => !compact && ZoomFactor < MaxZoom;
    internal bool CanZoomOut => ZoomFactor > 1;
    internal void ZoomIn() => ZoomAt(ZoomFactor * 2, 0.5);
    internal void ZoomOut() => ZoomAt(ZoomFactor / 2, 0.5);
    internal void ResetZoom() => ZoomAt(1, 0.5);

    public EqualizerGraph()
    {
        Focusable = true;
        ClipToBounds = true;
        MinHeight = 145;
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
        insert = new MenuItem
        {
            InputGesture = new KeyGesture(Key.Insert),
            Icon = new VectorPath
            {
                Width = 19, Height = 18, Stretch = Stretch.Uniform,
                Stroke = Mint, StrokeThickness = 1.6,
                Data = Geometry.Parse("M1,14 C5,14 5,6 8,6 C11,6 11,14 15,14 M7,6 A1.3,1.3 0 1 1 9.6,6 A1.3,1.3 0 1 1 7,6 M15,2 V8 M12,5 H18")
            }
        };
        insert.Click += (_, _) =>
        {
            if (contextBand is { } location)
                BandAdded?.Invoke(location.Hz, location.Db);
            else
                AddDefaultRequested?.Invoke();
        };
        ContextRequested += (_, e) =>
        {
            contextBand = null;
            if (e.TryGetPosition(this, out var point))
            {
                if (!Plot.Contains(point))
                    e.Handled = true;
                else
                    contextBand = ValuesAt(point);
            }
        };
        editorMenu = new ContextMenu { Items = { insert } };
        ContextMenu = editorMenu;
        RefreshLabels();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Changed += RefreshLabels;
        RefreshLabels();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelDrag();
        Changed -= RefreshLabels;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextElement.FontFamilyProperty)
        {
            labels.Clear();
            InvalidateVisual();
        }
    }

    private void RefreshLabels()
    {
        AutomationProperties.SetName(this, Text(compact ? "Graph.CompactName" : "Graph.Name"));
        AutomationProperties.SetHelpText(this, compact ? Text("Graph.CompactHelp") : Text("Graph.KeyboardHelp") + " " + Text("Graph.KeyboardZoom"));
        ToolTip.SetTip(this, compact ? Text("Home.QuickCurve") : Text("Graph.PointerHelp") + "\n" + Text("Graph.ZoomHelp"));
        insert.Header = Text("Graph.AddBand");
        labels.Clear();
        InvalidateVisual();
    }

    internal void Update(DirectEffectSettings settings, int sampleRate, int selectedBand,
        EqChannel channel = EqChannel.All, bool showHeadphoneCorrection = true, int channelMask = 0)
    {
        double previousHz = (uint)selected < (uint)bands.Length ? bands[selected].FrequencyHz : 0;
        if (bands.Length == 0 || rate != sampleRate || this.channel != channel || this.settings != settings ||
            includeCorrection != showHeadphoneCorrection || this.channelMask != channelMask)
        {
            CancelDrag();
            if (rate != sampleRate)
                SetSpectrum([], 0);
            this.settings = settings;
            bands = settings.GetBands();
            rate = sampleRate;
            this.channel = channel;
            this.channelMask = channelMask;
            includeCorrection = showHeadphoneCorrection;
            ResetRange();
        }
        if (CanZoomOut && Editable(selectedBand) && (selectedBand != selected || previousHz != bands[selectedBand].FrequencyHz))
        {
            double fraction = Fraction(bands[selectedBand].FrequencyHz);
            if (fraction < 0 || fraction > 1)
                SetViewStart(viewStart + (fraction - 0.5) / ZoomFactor);
        }
        selected = selectedBand;
        InvalidateVisual();
    }

    internal void SetSpectrum(ReadOnlySpan<float> dbfs, int sampleRate)
    {
        bool hadSpectrum = spectrumRate > 0;
        if (!compact && dbfs.Length >= 2 && sampleRate > 20)
        {
            if (spectrumBins.Length != dbfs.Length)
                spectrumBins = new float[dbfs.Length];
            dbfs.CopyTo(spectrumBins);
            spectrumRate = sampleRate;
        }
        else
            spectrumRate = 0;
        if (!hadSpectrum && spectrumRate == 0)
            return;
        spectrum = null;
        curveDirty |= hadSpectrum != (spectrumRate > 0);
        InvalidateVisual();
    }

    private Rect Plot => compact
        ? new(49, 12, Math.Max(1, Bounds.Width - 70), Math.Max(1, Bounds.Height - 39))
        : new(40, 25, Math.Max(1, Bounds.Width - (spectrumRate > 0 ? 85 : 64)), Math.Max(1, Bounds.Height - 54));
    private double MinHz => compact ? 20 : 10;
    private double MaxHz => HasRate ? Math.Min(20000, rate * 0.499) : 20000;
    private bool HasRate => rate * 0.499 > MinHz;
    private bool Editable(int index) => !compact && (uint)index < (uint)bands.Length && bands[index].Channel == channel;
    private bool Visible(int index) => Editable(index) && Fraction(Marker(index).FrequencyHz) is >= -1e-9 and <= 1.000000001;
    private EqBand Marker(int index) => index == dragged && preview != null ? preview : bands[index];
    private static bool HasGain(EqBand band) => band.Type is not (EqBandType.HighPass or EqBandType.LowPass);

    private void ResetRange()
    {
        fullLogRange = Math.Log(MaxHz / MinHz);
        curveDirty = true;
        spectrum = null;
        InvalidateVisual();
    }

    private void ZoomAt(double zoom, double anchor)
    {
        zoom = compact ? 1 : Math.Clamp(zoom, 1, MaxZoom);
        if (zoom == ZoomFactor || dragPointer != null) return;
        double next = viewStart + anchor * (1 / ZoomFactor - 1 / zoom);
        ZoomFactor = zoom;
        SetViewStart(next);
        ZoomChanged?.Invoke();
    }

    private void SetViewStart(double start)
    {
        viewStart = Math.Clamp(start, 0, 1 - 1 / ZoomFactor);
        curveDirty = true;
        spectrum = null;
        InvalidateVisual();
    }

    private double Fraction(double hz) => (Math.Log(hz / MinHz) / fullLogRange - viewStart) * ZoomFactor;
    private double Hz(double x) => MinHz * Math.Exp((viewStart + x / ZoomFactor) * fullLogRange);
    private double X(double hz) => Plot.X + Plot.Width * Fraction(hz);
    private double Y(double db) => Plot.Center.Y - Plot.Height * db / (2 * gainRange);
    private Point Position(EqBand band) => new(X(band.FrequencyHz), Y(band.GainDb));
    private (double Hz, double Db) ValuesAt(Point point)
    {
        double x = Math.Clamp((point.X - Plot.X) / Plot.Width, 0, 1);
        double y = Math.Clamp((point.Y - Plot.Y) / Plot.Height, 0, 1);
        return (Math.Round(Hz(x), 1), Math.Clamp(Math.Round((1 - 2 * y) * gainRange, 1), -GainLimit, GainLimit));
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        dc.FillRectangle(Surface, new Rect(Bounds.Size));
        if (Bounds.Width < 85 || Bounds.Height < 70)
            return;
        if (curveDirty || curveSize != Bounds.Size)
            BuildCurves();
        int halfTicks = compact && Plot.Height >= 90 ? 3 : 2;
        for (int step = -halfTicks; step <= halfTicks; step++)
        {
            double db = step * gainRange / halfTicks;
            double y = Y(db);
            dc.DrawLine(step == 0 ? ZeroLine : GridLine, new Point(Plot.X, y), new Point(Plot.Right, y));
            if (compact && step != 0 && Math.Abs(step) != halfTicks)
                continue;
            string label = db.ToString("+0;−0;0", Culture);
            if (compact) label += " " + Text("Graph.Unit.Db");
            DrawText(dc, label, new Point(Plot.X - (compact ? 27 : 17), y), Label);
        }
        if (!compact) DrawText(dc, Text("Graph.Unit.Db"), new Point(Plot.X - 17, 9), Label);
        double lastLabelX = double.NegativeInfinity;
        var ticks = compact ? CompactTicks : ZoomFactor >= 5 ? DetailTicks : CanZoomOut ? ZoomTicks : TicksHz;
        foreach (double hz in ticks)
        {
            double x = X(hz);
            if (x > Plot.Right + 0.001) break;
            if (x < Plot.X - 0.001 || CanZoomOut && x - lastLabelX < (ZoomFactor >= 5 ? 43 : 35)) continue;
            dc.DrawLine(GridLine, new Point(x, Plot.Y), new Point(x, Plot.Bottom));
            if (x - lastLabelX < (compact ? 27 : 34)) continue;
            string label = hz >= 1000 ? Text("Graph.Unit.KiloTick", hz / 1000) : hz.ToString("g", Culture);
            DrawText(dc, label, new Point(x, Plot.Bottom + 15), Label);
            lastLabelX = x;
        }
        DrawText(dc, Text("Graph.Unit.Hz"), new Point(Plot.X - (compact ? 27 : 20), Plot.Bottom + 15), Label);
        if (spectrumRate > 0)
        {
            DrawText(dc, Text("Graph.Unit.DbFs"), new Point(Plot.Right + 21, 9), SpectrumInk);
            for (int level = 0; level >= -90; level -= 30)
                DrawText(dc, level.ToString(Culture), new Point(Plot.Right + 21, Plot.Y - Plot.Height * level / 90), SpectrumInk);
            var spectrumPath = spectrum == null || spectrumSize != Bounds.Size ? BuildSpectrum() : spectrum;
            using (dc.PushClip(Plot))
                dc.DrawGeometry(null, SpectrumLine, spectrumPath);
        }
        using (dc.PushClip(Plot))
        {
            if (area != null) dc.DrawGeometry(Area, null, area);
            foreach (var curve in curves)
                dc.DrawGeometry(null, curve.Pen, curve.Geometry);
        }
        if (!HasRate)
            DrawText(dc, Text(compact ? "Graph.CompactRate" : "Graph.RateUnknown"), new Point(Plot.Center.X, Plot.Y + 13), Label);
        else if (channel != EqChannel.All && channelMask != 0 && (channelMask & (int)channel) == 0)
            DrawText(dc, Text("Graph.ChannelUnavailable"), new Point(Plot.Center.X, Plot.Y + 13), Label);
        for (int i = 0; i < bands.Length; i++)
            if (Visible(i) && i != selected)
                DrawMarker(dc, i, false);
        if (Visible(selected))
            DrawMarker(dc, selected, true);
        if (!compact && IsKeyboardFocusWithin)
            dc.DrawRectangle(null, FocusRing, new Rect(1, 1, Bounds.Width - 2, Bounds.Height - 2));
    }

    private StreamGeometry BuildSpectrum()
    {
        spectrumSize = Bounds.Size;
        spectrum = new StreamGeometry();
        int columns = Math.Clamp((int)(Plot.Width / 3), 40, 350);
        double binsPerHz = 2.0 * (spectrumBins.Length - 1) / spectrumRate;
        bool started = false;
        using var line = spectrum.Open();
        for (int i = 0; i <= columns; i++)
        {
            double hz = Hz((double)i / columns);
            if (hz > 0.5 * spectrumRate)
                break;
            if (hz * binsPerHz < 1)
                continue;
            double previousHz = Hz((double)(i - 1) / columns);
            int from = Math.Clamp((int)Math.Ceiling(previousHz * binsPerHz), 1, spectrumBins.Length - 1);
            int to = Math.Clamp((int)Math.Floor(hz * binsPerHz), from, spectrumBins.Length - 1);
            float peak = -90;
            for (int bin = from; bin <= to; bin++)
                if (float.IsFinite(spectrumBins[bin]))
                    peak = Math.Max(peak, spectrumBins[bin]);
            var point = new Point(X(hz), Plot.Y - Plot.Height * Math.Clamp(peak, -90, 0) / 90);
            if (started)
                line.LineTo(point);
            else
            {
                line.BeginFigure(point, false);
                started = true;
            }
        }
        if (started)
            line.EndFigure(false);
        return spectrum;
    }

    private void BuildCurves()
    {
        curveDirty = false;
        curveSize = Bounds.Size;
        curves.Clear();
        area = null;
        gainRange = compact ? 6 : GainLimit;
        if (!HasRate)
            return;
        var plotted = bands;
        if (preview is not null && dragged >= 0)
        {
            plotted = [.. bands];
            plotted[dragged] = preview;
        }
        var channels = PlottedChannels(plotted);
        if (channels.Length == 0) return;
        var correction = includeCorrection ? settings.GetHeadphoneBands() : [];
        var manual = new EqResponse(plotted.Where(b => b.Channel == EqChannel.All).ToArray(), rate);
        var tuned = correction.Length == 0 ? null : new EqResponse(correction, rate);
        int samples = Math.Clamp((int)Plot.Width, 100, 1400);
        var anchors = plotted.Concat(correction).Where(b => b.IsActive && Fraction(b.FrequencyHz) is >= 0 and <= 1)
            .Select(b => b.FrequencyHz).ToArray();
        int length = samples + 1 + anchors.Length;
        if (samplesHz.Length != length)
        {
            samplesHz = new double[length];
            baseLevels = new double[length];
        }
        var frequencies = samplesHz;
        for (int i = 0; i <= samples; i++) frequencies[i] = Hz((double)i / samples);
        if (anchors.Length > 0)
        {
            anchors.CopyTo(frequencies, samples + 1);
            Array.Sort(frequencies);
        }
        var common = baseLevels;
        if (tuned is not null && correctionLevels.Length != length)
        {
            correctionLevels = new double[length];
            tunedLevels = new double[length];
        }
        double[]? adjustment = tuned is null ? null : correctionLevels;
        for (int i = 0; i < frequencies.Length; i++)
        {
            common[i] = manual.GainAt(frequencies[i], EqChannel.All) + (settings.UsePostProcessingGain ? settings.GainDb : 0);
            if (adjustment != null)
                adjustment[i] = tuned!.GainAt(frequencies[i], EqChannel.All);
        }

        var traces = new List<(double[] Levels, Pen Stroke)>();
        for (int i = 0; i < channels.Length; i++)
        {
            var path = channels[i];
            var levels = common;
            if (path != EqChannel.All)
            {
                var response = new EqResponse(plotted.Where(b => b.Channel == path).ToArray(), rate);
                levels = new double[frequencies.Length];
                for (int j = 0; j < levels.Length; j++)
                    levels[j] = common[j] + response.GainAt(frequencies[j], path);
            }
            if (adjustment != null)
            {
                traces.Add((levels, UncorrectedCurve));
                double[] corrected = path == EqChannel.All ? tunedLevels : new double[levels.Length];
                for (int j = 0; j < levels.Length; j++) corrected[j] = levels[j] + adjustment[j];
                levels = corrected;
            }
            traces.Add((levels, i % 2 == 0 ? MainCurve : AlternateCurve));
        }
        if (compact)
        {
            double peak = traces.Max(trace => trace.Levels.Max(Math.Abs));
            gainRange = Math.Clamp(6 * Math.Ceiling(peak / 6), 6, 48);
        }
        foreach (var (levels, stroke) in traces)
            AddCurve(frequencies, levels, stroke);
    }

    private EqChannel[] PlottedChannels(EqBand[] plotted)
    {
        if (channel != EqChannel.All)
            return channelMask == 0 || (channelMask & (int)channel) != 0 ? [channel] : [];
        var filtered = plotted.Where(b => b.IsActive && b.FrequencyHz < rate * 0.5 && b.Channel != EqChannel.All)
            .Select(b => b.Channel).ToHashSet();
        if (channelMask == 0)
            return [EqChannel.All, .. filtered.Order()];
        return Enum.GetValues<EqChannel>().Where(ch => (channelMask & (int)ch) != 0)
            .Select(ch => filtered.Contains(ch) ? ch : EqChannel.All).Distinct().ToArray();
    }

    private void AddCurve(double[] frequencies, double[] levels, Pen pen)
    {
        var geometry = new StreamGeometry();
        using var fill = area == null && pen == MainCurve ? (area = new StreamGeometry()).Open() : null;
        using var line = geometry.Open();
        fill?.BeginFigure(new Point(Plot.X, Y(0)), true);
        for (int i = 0; i < frequencies.Length; i++)
        {
            var point = new Point(X(frequencies[i]), Y(Math.Clamp(levels[i], -60, 60)));
            if (i == 0) line.BeginFigure(point, false);
            else line.LineTo(point);
            fill?.LineTo(point);
        }
        line.EndFigure(false);
        fill?.LineTo(new Point(Plot.Right, Y(0)));
        fill?.EndFigure(true);
        curves.Add((geometry, pen));
    }

    private void DrawMarker(DrawingContext dc, int index, bool active)
    {
        var band = Marker(index);
        Point center = Position(band);
        bool audible = band.Enabled && (!HasRate || band.FrequencyHz < rate * 0.5);
        IBrush fill = audible ? (active ? Mint : Ink) : Surface;
        int radius = active ? 9 : 8;
        dc.DrawEllipse(fill, audible ? MarkerEdge : ZeroLine, center, radius, radius);
        DrawText(dc, (index + 1).ToString(Culture), center, audible ? Surface : Label);
        if (active)
            dc.DrawEllipse(null, FocusRing, center, radius + 3, radius + 3);
    }

    private void DrawText(DrawingContext dc, string value, Point center, IBrush color)
    {
        if (!labels.TryGetValue((value, color), out var text))
        {
            text = new FormattedText(value, Culture, FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this)), 11, color);
            labels.Add((value, color), text);
        }
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    private int Hit(Point point)
    {
        double nearest = 14 * 14;
        int hit = -1;
        for (int i = 0; i < bands.Length; i++)
        {
            if (!Visible(i))
                continue;
            var offset = point - Position(Marker(i));
            double distance = offset.X * offset.X + offset.Y * offset.Y;
            if (distance < nearest || distance == nearest && i == selected)
                (nearest, hit) = (distance, i);
        }
        return hit;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (compact || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || dragPointer != null)
            return;
        Focus();
        Point point = e.GetPosition(this);
        int hit = Hit(point);
        if (hit >= 0)
        {
            BandSelected?.Invoke(hit);
            if (!Visible(hit))
                return;
            dragged = hit;
            dragOffset = Position(bands[hit]) - point;
        }
        else if (e.ClickCount == 2 && Plot.Contains(point))
        {
            var (hz, db) = ValuesAt(point);
            BandAdded?.Invoke(hz, db);
            e.Handled = true;
            return;
        }
        else if (!CanZoomOut || !Plot.Contains(point))
            return;

        pressedAt = point;
        panStart = viewStart;
        dragPointer = e.Pointer;
        dragPointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer == dragPointer)
            PreviewDrag(e.GetPosition(this));
    }

    private void PreviewDrag(Point point)
    {
        Vector delta = point - pressedAt;
        if (dragged < 0)
        {
            SetViewStart(panStart - delta.X / (Plot.Width * ZoomFactor));
            return;
        }
        if (preview is null && Math.Abs(delta.X) < 3 && Math.Abs(delta.Y) < 3)
            return;
        var original = bands[dragged];
        var (hz, db) = ValuesAt(point + dragOffset);
        var next = original with
        {
            FrequencyHz = delta.X == 0 ? original.FrequencyHz : hz,
            GainDb = delta.Y == 0 || !HasGain(original) ? original.GainDb : db
        };
        if (next == preview)
            return;
        preview = next;
        curveDirty = true;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != dragPointer)
            return;
        PreviewDrag(e.GetPosition(this));
        int index = dragged;
        var band = preview;
        CancelDrag();
        if (band != null && band != bands[index])
            BandMoved?.Invoke(index, band.FrequencyHz, band.GainDb);
        e.Handled = true;
    }

    private void CancelDrag()
    {
        var pointer = dragPointer;
        dragPointer = null;
        dragged = -1;
        if (preview != null)
        {
            preview = null;
            curveDirty = true;
            InvalidateVisual();
        }
        if (pointer?.Captured == this)
            pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == dragPointer)
            CancelDrag();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (compact || dragPointer != null || e.Delta.Y == 0) return;
        var point = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && Plot.Contains(point))
        {
            ZoomAt(ZoomFactor * Math.Pow(2, e.Delta.Y * 0.5), (point.X - Plot.X) / Plot.Width);
            e.Handled = true;
            return;
        }
        int index = Hit(point);
        if (index >= 0)
        {
            BandSelected?.Invoke(index);
            QualityAdjusted?.Invoke(index, Math.Clamp(Math.Round(bands[index].Q * Math.Pow(1.12, e.Delta.Y), 3), 0.1, 30));
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (compact) return;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is (Key.Left or Key.Right) && CanZoomOut && dragPointer == null)
        {
            SetViewStart(viewStart + (e.Key == Key.Left ? -0.2 : 0.2) / ZoomFactor);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None && !(e.KeyModifiers == KeyModifiers.Shift && e.Key == Key.OemPlus))
            return;
        if (e.Key == Key.Escape && dragPointer != null)
        {
            if (dragged < 0) SetViewStart(panStart);
            CancelDrag();
        }
        else if (e.Key is Key.Add or Key.OemPlus)
            ZoomIn();
        else if (e.Key is Key.Subtract or Key.OemMinus)
            ZoomOut();
        else if (e.Key == Key.Home)
            ResetZoom();
        else if (e.Key == Key.Insert)
            AddDefaultRequested?.Invoke();
        else if (e.Key == Key.Delete && Visible(selected))
            DeleteRequested?.Invoke();
        else if (Visible(selected) && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var band = bands[selected];
            if (e.Key is Key.Left or Key.Right)
            {
                double hz = band.FrequencyHz * Math.Pow(2, (e.Key == Key.Left ? -1.0 : 1.0) / 12);
                BandMoved?.Invoke(selected, Math.Clamp(Math.Round(hz, 2), 1, 384000), band.GainDb);
            }
            else if (HasGain(band))
                BandMoved?.Invoke(selected, band.FrequencyHz, Math.Clamp(band.GainDb + (e.Key == Key.Up ? 0.5 : -0.5), -GainLimit, GainLimit));
        }
        else
            return;
        e.Handled = true;
    }
}
