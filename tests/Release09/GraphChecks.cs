using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ProAtmos.Desktop;
using ProAtmos.Direct;

internal static class GraphChecks
{
    internal static void Run()
    {
        var graph = new EqualizerGraph();
        var window = new Window { Width = 840, Height = 350, Content = graph };
        var settings = new DirectEffectSettings(Spatial: false);
        var edits = new List<int>();
        var moves = new List<int>();
        graph.QualityAdjusted += (index, _) => edits.Add(index);
        graph.BandMoved += (index, _, _) => moves.Add(index);
        graph.Update(settings, 48000, -1, EqChannel.Left, channelMask: 3);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var center = graph.TranslatePoint(new Point(40 + (graph.Bounds.Width - 64) * Math.Log(125.0 / 10) / Math.Log(2000),
                25 + (graph.Bounds.Height - 54) / 2), window)!.Value;
            graph.Focus();
            Wheel(center);
            Up();
            Require(edits.Count == 0 && moves.Count == 0, "Empty Left scope must not edit a hidden common band.");

            graph.Update(settings with { Bands = [new(EqBandType.Peak, 125, 0, 1, EqChannel.Left)] }, 48000, 3,
                EqChannel.Left, channelMask: 3);
            Wheel(center);
            Up();
            Require(edits.SequenceEqual([3]) && moves.SequenceEqual([3]), "Only the visible left band receives edits.");

            graph.Update(settings, 48000, 0, channelMask: 3);
            window.MouseWheel(center, new(0, 2), RawInputModifiers.Control);
            Require(graph.ZoomFactor == 2 && graph.CanZoomOut && edits.Count == 1, "Ctrl + wheel zooms without changing Q.");
            Wheel(center);
            Require(edits.SequenceEqual([3, 0]), "The band under the pointer keeps its position after zooming.");

            Point start = new(420, 60), end = new(280, 60);
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            Wheel(center);
            Require(edits.Count == 2, "The old position must be empty after panning.");
            Wheel(center + (end - start));
            Require(edits.SequenceEqual([3, 0, 0]) && moves.Count == 1, "Dragging the grid moves the view without writing EQ changes.");
            graph.SetSpectrum(Enumerable.Range(0, 512).Select(i => (float)(-60 + 24 * Math.Sin(i))).ToArray(), 48000);
            Render();
            graph.ResetZoom();
            graph.SetSpectrum([], 0);
            Wheel(center);
            Require(graph.ZoomFactor == 1 && !graph.CanZoomOut && edits.Count == 4, "Reset restores the full frequency range.");
            for (int i = 0; i < 10; i++) graph.ZoomIn();
            Require(!graph.CanZoomIn, "The zoom range is bounded.");
            Up();
            Require(moves.Count == 1, "Arrow keys cannot move an off-screen band.");
            graph.ZoomOut();
            Require(graph.CanZoomIn, "Zoom out re-enables zoom in.");

            graph.IsCompact = true;
            graph.ZoomIn();
            Wheel(center);
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            Require(!graph.Focusable && graph.ContextMenu is null && graph.ZoomFactor == 1 && edits.Count == 4,
                "The home graph cannot intercept editor actions.");
            window.Width = 375;
            window.Height = 148;
            var preset = new HeadphoneCorrection("test", "1", 0, [new(EqBandType.Peak, 2000, -4, 1)]);
            byte[] flat = Draw(settings);
            Require(flat.SequenceEqual(Draw(settings with { HeadphoneCorrection = preset with { StrengthPercent = 0 } })),
                "A zero-strength profile does not draw an active correction.");
            var corrected = settings with { HeadphoneCorrection = preset, HeadphoneBassDb = 2 };
            byte[] bass = Draw(settings with { HeadphoneBassDb = 2 });
            byte[] tuned = Draw(corrected);
            Require(!flat.SequenceEqual(bass) && !bass.SequenceEqual(tuned), "Bass and the model alter the preview separately.");
            Require(flat.SequenceEqual(Draw(corrected, false)), "The headphone curve disappears on a speaker output.");
            graph.Update(settings, 0, -1);
            Require(!flat.SequenceEqual(Render()), "An unknown sampling rate cannot be drawn as a flat response.");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS EQ channel isolation, zoom anchors, pan, reset, spectrum and read-only correction preview.");

        void Up()
        {
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, "");
            window.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, "");
        }

        void Wheel(Point position) => window.MouseWheel(position, new(0, 1), RawInputModifiers.None);

        byte[] Draw(DirectEffectSettings effects, bool headphones = true)
        {
            graph.Update(effects, 48000, -1, showHeadphoneCorrection: headphones, channelMask: 3);
            return Render();
        }

        byte[] Render()
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing graph render.");
            using var data = new MemoryStream();
            frame.Save(data, new PngBitmapEncoderOptions());
            return data.ToArray();
        }
    }

    private static void Require(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }
}
