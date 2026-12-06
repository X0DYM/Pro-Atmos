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
    private const double MinHz = 10;
    private const double GainLimit = 24;
    private static readonly double[] TicksHz = [10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000];
    private static readonly double[] TicksDb = [-24, -12, 0, 12, 24];
    private static readonly IBrush Surface = Brush.Parse("#161A1D");
    private static readonly IBrush Ink = Brush.Parse("#E3E9EA");
    private static readonly IBrush Label = Brush.Parse("#A7B3B7");
    private static readonly IBrush Mint = Brush.Parse("#A7E9C0");
    private static readonly IBrush Gold = Brush.Parse("#E6C181");
    private static readonly IBrush SpectrumInk = Brush.Parse("#85AAC5");
    private static readonly Pen GridLine = new(Brush.Parse("#2E393D"), 1);
    private static readonly Pen ZeroLine = new(Brush.Parse("#59686B"), 1);
    private static readonly Pen MainCurve = new(Mint, 2);
    private static readonly Pen AlternateCurve = new(Gold, 1.5);
    private static readonly Pen UncorrectedCurve = new(Label, 1);
    private static readonly Pen MarkerEdge = new(Surface, 1.5);
    private static readonly Pen FocusRing = new(Mint, 1);
    private static readonly Pen SpectrumLine = new(SpectrumInk, 1);

    private readonly Dictionary<(string, IBrush), FormattedText> labels = [];
    private readonly List<(StreamGeometry Geometry, Pen Pen)> curves = [];
    private readonly MenuItem insert;
    private DirectEffectSettings settings = new(Spatial: false);
    private EqBand[] bands = [];
    private EqChannel channel;
    private int channelMask;
    private bool includeCorrection;
    private int rate;
    private int selected = -1;
    private Size curveSize;
    private bool curveDirty = true;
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
        ContextMenu = new ContextMenu { Items = { insert } };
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
        AutomationProperties.SetName(this, Text("Graph.Name"));
        AutomationProperties.SetHelpText(this, Text("Graph.KeyboardHelp"));
        ToolTip.SetTip(this, Text("Graph.PointerHelp"));
        insert.Header = Text("Graph.AddBand");
        labels.Clear();
        InvalidateVisual();
    }

    internal void Update(DirectEffectSettings settings, int sampleRate, int selectedBand,
        EqChannel channel = EqChannel.All, bool showHeadphoneCorrection = true, int channelMask = 0)
    {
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
            curveDirty = true;
        }
        selected = selectedBand;
        InvalidateVisual();
    }

    internal void SetSpectrum(ReadOnlySpan<float> dbfs, int sampleRate)
    {
        bool hadSpectrum = spectrumRate > 0;
        if (dbfs.Length >= 2 && sampleRate > 20)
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

    private Rect Plot => new(40, 25, Math.Max(1, Bounds.Width - (spectrumRate > 0 ? 85 : 64)), Math.Max(1, Bounds.Height - 54));
    private double MaxHz => rate > 20 ? Math.Min(20000, rate * 0.499) : 20000;
    private bool HasRate => MaxHz > MinHz && rate > 20;
    private bool Visible(int index) => (uint)index < (uint)bands.Length && bands[index].Channel == channel;
    private EqBand Marker(int index) => index == dragged && preview != null ? preview : bands[index];
    private static bool HasGain(EqBand band) => band.Type is not (EqBandType.HighPass or EqBandType.LowPass);

    private double X(double hz) => Plot.X + Plot.Width * Math.Log(Math.Clamp(hz, MinHz, MaxHz) / MinHz) / Math.Log(MaxHz / MinHz);
    private double Y(double db) => Plot.Center.Y - Plot.Height * db / (2 * GainLimit);
    private Point Position(EqBand band) => new(X(band.FrequencyHz), Y(band.GainDb));
    private (double Hz, double Db) ValuesAt(Point point)
    {
        double x = Math.Clamp((point.X - Plot.X) / Plot.Width, 0, 1);
        double y = Math.Clamp((point.Y - Plot.Y) / Plot.Height, 0, 1);
        return (Math.Round(MinHz * Math.Pow(MaxHz / MinHz, x), 1), Math.Round((1 - 2 * y) * GainLimit, 1));
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        dc.FillRectangle(Surface, new Rect(Bounds.Size));
        if (Bounds.Width < 85 || Bounds.Height < 70)
            return;
        foreach (double db in TicksDb)
        {
            double y = Y(db);
            dc.DrawLine(db == 0 ? ZeroLine : GridLine, new Point(Plot.X, y), new Point(Plot.Right, y));
            DrawText(dc, db.ToString("+0;−0;0", Culture), new Point(Plot.X - 17, y), Label);
        }
        DrawText(dc, Text("Graph.Unit.Db"), new Point(Plot.X - 17, 9), Label);
        double lastLabelX = double.NegativeInfinity;
        foreach (double hz in TicksHz)
        {
            if (hz > MaxHz)
                break;
            double x = X(hz);
            dc.DrawLine(GridLine, new Point(x, Plot.Y), new Point(x, Plot.Bottom));
            if (x - lastLabelX < 34)
                continue;
            string label = hz >= 1000 ? Text("Graph.Unit.KiloTick", hz / 1000) : hz.ToString("g", Culture);
            DrawText(dc, label, new Point(x, Plot.Bottom + 15), Label);
            lastLabelX = x;
        }
        DrawText(dc, Text("Graph.Unit.Hz"), new Point(Plot.X - 20, Plot.Bottom + 15), Label);
        if (curveDirty || curveSize != Bounds.Size)
            BuildCurves();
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
            foreach (var curve in curves)
                dc.DrawGeometry(null, curve.Pen, curve.Geometry);
        if (!HasRate)
            DrawText(dc, Text("Graph.RateUnknown"), new Point(Plot.Center.X, Plot.Y + 13), Label);
        else if (channel != EqChannel.All && channelMask != 0 && (channelMask & (int)channel) == 0)
            DrawText(dc, Text("Graph.ChannelUnavailable"), new Point(Plot.Center.X, Plot.Y + 13), Label);
        for (int i = 0; i < bands.Length; i++)
            if (Visible(i) && i != selected)
                DrawMarker(dc, i, false);
        if (Visible(selected))
            DrawMarker(dc, selected, true);
        if (IsKeyboardFocusWithin)
            dc.DrawRectangle(null, FocusRing, new Rect(1, 1, Bounds.Width - 2, Bounds.Height - 2));
    }

    private StreamGeometry BuildSpectrum()
    {
        spectrumSize = Bounds.Size;
        spectrum = new StreamGeometry();
        int columns = Math.Clamp((int)(Plot.Width / 3), 40, 350);
        double binsPerHz = 2.0 * (spectrumBins.Length - 1) / spectrumRate;
        double logRange = Math.Log(MaxHz / MinHz);
        bool started = false;
        using var line = spectrum.Open();
        for (int i = 0; i <= columns; i++)
        {
            double hz = MinHz * Math.Exp(logRange * i / columns);
            if (hz > 0.5 * spectrumRate)
                break;
            if (hz * binsPerHz < 1)
                continue;
            double previousHz = MinHz * Math.Exp(logRange * (i - 1) / columns);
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
        if (!HasRate)
            return;
        var plotted = bands;
        if (preview is not null && dragged >= 0)
        {
            plotted = [.. bands];
            plotted[dragged] = preview;
        }
        var response = new EqResponse(plotted, rate);
        var correction = includeCorrection ? settings.GetHeadphoneBands() : [];
        var corrected = correction.Length == 0 ? null : new EqResponse([.. plotted, .. correction], rate);
        var channels = PlottedChannels(plotted);
        int samples = Math.Clamp((int)(Plot.Width / 2), 80, 650);
        for (int i = 0; i < channels.Length; i++)
        {
            var path = channels[i];
            var pen = i % 2 == 0 ? MainCurve : AlternateCurve;
            AddCurve(response, path, corrected == null ? pen : UncorrectedCurve, samples);
            if (corrected != null)
                AddCurve(corrected, path, pen, samples);
        }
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

    private void AddCurve(EqResponse response, EqChannel path, Pen pen, int samples)
    {
        var geometry = new StreamGeometry();
        using (var line = geometry.Open())
        {
            for (int i = 0; i <= samples; i++)
            {
                double fraction = (double)i / samples;
                double hz = MinHz * Math.Pow(MaxHz / MinHz, fraction);
                double db = response.GainAt(hz, path) + (settings.UsePostProcessingGain ? settings.GainDb : 0);
                var point = new Point(Plot.X + Plot.Width * fraction, Y(Math.Clamp(db, -60, 60)));
                if (i == 0)
                    line.BeginFigure(point, false);
                else
                    line.LineTo(point);
            }
            line.EndFigure(false);
        }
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
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || dragPointer != null)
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
            pressedAt = point;
            dragPointer = e.Pointer;
            dragPointer.Capture(this);
            e.Handled = true;
        }
        else if (e.ClickCount == 2 && Plot.Contains(point))
        {
            var (hz, db) = ValuesAt(point);
            BandAdded?.Invoke(hz, db);
            e.Handled = true;
        }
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
        int index = Hit(e.GetPosition(this));
        if (index >= 0 && dragPointer == null && e.Delta.Y != 0)
        {
            BandSelected?.Invoke(index);
            QualityAdjusted?.Invoke(index, Math.Clamp(Math.Round(bands[index].Q * Math.Pow(1.12, e.Delta.Y), 3), 0.1, 30));
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        if (e.Key == Key.Escape && dragPointer != null)
            CancelDrag();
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
