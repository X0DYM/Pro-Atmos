using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProAtmos;
using ProAtmos.Core;
using ProAtmos.Desktop;
using ProAtmos.Direct;
using ProAtmos.Localization;
using StudioApp = ProAtmos.Desktop.App;

return Checks.Run(args);

internal static class Checks
{
    private const string Usb = "fixture-usb";
    private const string Interface = "fixture-interface-pair-3-4";
    private static readonly Guid UsbGuid = new("ea666c73-4b6a-4b8e-9af7-9fcde44bf395");
    private static readonly Guid LineGuid = new("ede7136a-8704-4c79-8dc6-7f6bf17e05c0");
    private static readonly OutputDevice Dac = new(Usb, "USB DAC · Studio", 96000, 2, 3, true,
        PersistentGuid: UsbGuid);
    private static readonly OutputDevice Line = new(Interface,
        "Студийный интерфейс · выходы 3–4 · очень длинное имя модели для проверки подписей",
        48000, 2, 3, PersistentGuid: LineGuid);

    public static int Run(string[] args)
    {
        HeadphoneReferenceChecks.Run();
        UiLanguage.Set("ru-RU");
        DesktopFonts.Configure(AppBuilder.Configure<StudioApp>()).UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false
        }).SetupWithoutStarting();
        LocalizationChecks.Run();
        ToolsLocalizationChecks.Run(args);
        VariantChecks.Run();
        GraphChecks.Run();

        var fixture = new Fixture([Dac, Line]);
        var preferences = new Preferences(Output: Usb,
            EffectProfiles: new() { [Usb] = new(Spatial: true, DepthPercent: 65) },
            DraftOutputs: [Usb]);
        string? recorded = null;
        var window = new StudioWindow(fixture, preferences, state => recorded = JsonSerializer.Serialize(state));
        Require(window.WindowStartupLocation == WindowStartupLocation.CenterScreen, "The studio opens centered in the work area.");
        var nominal = new Size(window.Width, window.Height);
        foreach (var scale in new[] { 1d, 1.25, 1.5, 1.75, 2d })
        {
            window.FitToWorkArea(new PixelRect(0, 0, (int)(1280 * scale), (int)(752 * scale)), scale);
            Require(window.Height + 64 <= 752 && window.Height >= window.MinHeight && window.Width == nominal.Width,
                "The title and A/B toolbar fit above the taskbar on a 1280 × 800 display.");
            window.Height = nominal.Height;
        }
        window.Show();
        Wait(() => Get<Button>(window, "ProcessButton").IsEnabled, "initial device status");
        var outputs = Get<ComboBox>(window, "Outputs");
        var graph = Get<Control>(window, "Graph");
        var bands = Get<ComboBox>(window, "BandBox");
        var add = Get<Button>(window, "AddButton");
        var remove = Get<Button>(window, "RemoveButton");
        var undo = Get<Button>(window, "UndoButton");
        var status = Get<TextBlock>(window, "StatusLine");

        Require(outputs.Items.Count == 2 && outputs.SelectedIndex == 0, "Both fixture outputs are visible and USB is selected.");
        Require(add.Content is PathIcon && remove.Content is PathIcon, "Band actions have drawn vector icons.");
        Require(graph.ContextMenu?.Items.OfType<MenuItem>().Single().Icon is Control, "Graph context menu has a drawn add icon.");
        Require(bands.Items.Count == 3, "Initial quick bands are present.");
        Require(Get<Control>(window, "SoundPage").IsVisible && !graph.IsEffectivelyVisible, "Sound opens first.");
        Capture(window, args, "studio-default.png");
        Click(window, Get<Button>(window, "EqTab"));
        Wait(() => graph.IsEffectivelyVisible, "one-click EQ");

        Click(window, add);
        Require(bands.Items.Count == 4 && bands.SelectedIndex == 3 && remove.IsEnabled, "Add reveals the selected extra band and remove action.");
        Click(window, remove);
        Require(bands.Items.Count == 3, "Remove deletes the extra band.");
        Click(window, undo);
        Require(bands.Items.Count == 4, "Undo restores the extra band.");

        Require(graph.Focus(), "Graph accepts keyboard focus.");
        window.KeyPress(Key.Insert, RawInputModifiers.None, PhysicalKey.Insert, "");
        window.KeyRelease(Key.Insert, RawInputModifiers.None, PhysicalKey.Insert, "");
        Require(bands.Items.Count == 5, "Insert adds a band while the graph has focus.");
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, "");
        window.KeyRelease(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, "");
        Require(bands.Items.Count == 4, "Delete removes the selected extra band.");

        var point = LocalPoint(window, graph, new(graph.Bounds.Width * 0.28, graph.Bounds.Height * 0.34));
        window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
        var menu = graph.ContextMenu!;
        Wait(() => menu.IsOpen, "graph context menu");
        menu.Items.OfType<MenuItem>().Single().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Require(bands.Items.Count == 5, "Graph context command adds a band.");
        var frequencyText = Get<TextBox>(window, "FrequencyInput").Text;
        Require(double.TryParse(frequencyText, out var frequency) && frequency is > 30 and < 300,
            $"Context command follows the pointer position. Parsed {frequencyText} Hz.");

        Get<Slider>(window, "OutputGain").Value = 3;
        fixture.FailNextApply = true;
        Click(window, Get<Button>(window, "ProcessButton"));
        Wait(() => status.Text?.Contains("Не удалось применить", StringComparison.Ordinal) == true, "failed apply status");
        Require(fixture.Applied.Count == 0 && Get<Slider>(window, "OutputGain").Value == 3,
            "A rejected apply keeps the edited gain without changing either actual output.");
        Click(window, Get<Button>(window, "ProcessButton"));
        Wait(() => fixture.Applied.ContainsKey(Usb), "application of USB profile");
        var applied = fixture.Applied[Usb];
        Require(applied is { Spatial: true, DepthPercent: 65, GainDb: 3, UsePostProcessingGain: true },
            "The selected endpoint receives the imported room and new master gain.");
        Require(!fixture.Applied.ContainsKey(Interface), "The second endpoint remains untouched.");

        Click(window, Get<Button>(window, "CompareBefore"));
        Wait(() => fixture.Preview == (Usb, ComparisonMode.WithoutRoom), "temporary room comparison");
        Require(ReferenceEquals(applied, fixture.Applied[Usb]), "A/B preserves the applied snapshot.");

        CheckPresentation(window, fixture, args);

        fixture.BeforeReadOutputs = () => Get<Slider>(window, "OutputGain").Value = -4;
        fixture.Publish([Line with { IsDefault = true }]);
        Wait(() => status.Text?.Contains("отключён", StringComparison.OrdinalIgnoreCase) == true, "selected device disconnect state");
        Require(outputs.Items.Count == 2 && outputs.SelectedItem?.ToString()?.Contains("отключён") == true,
            "Disconnected selection is retained and the available endpoint remains selectable.");
        Require(!fixture.Applied.ContainsKey(Interface), "Hotplug does not apply the USB profile to the new default.");
        fixture.Publish([Dac with { IsDefault = false }, Line with { IsDefault = true }]);
        Wait(() => outputs.SelectedIndex == 0 && !outputs.SelectedItem!.ToString()!.Contains("отключён"), "USB reconnection");

        Require(Get<Button>(window, "ApplyButton").IsVisible && fixture.Applied[Usb].GainDb == 3 &&
            Get<Slider>(window, "OutputGain").Value == -4, "An interrupted edit must be available for explicit retry after reconnection.");
        Get<Slider>(window, "OutputGain").Value = 4;
        outputs.SelectedIndex = 1;
        Wait(() => fixture.Preview == (Usb, ComparisonMode.None), "A/B teardown on target change");
        var record = JsonSerializer.Deserialize<Preferences>(recorded ??
            throw new InvalidOperationException("The selected endpoint was not persisted."));
        Require(record?.Output == Interface && record.EffectProfiles?[Usb].GainDb == 4 &&
            fixture.Applied[Usb].GainDb == 4 && !fixture.Applied.ContainsKey(Interface),
            "The persisted selection and USB snapshot remain separate.");

        Click(window, Get<Button>(window, "HomeTab"));
        Click(window, Get<Button>(window, "ProfileButton"));
        Wait(() => window.OwnedWindows.OfType<HeadphoneDialog>().Any(), "headphone catalog window");
        var catalog = window.OwnedWindows.OfType<HeadphoneDialog>().Single();
        Get<TextBox>(catalog, "SearchBox").Text = "A3056";
        var products = Get<ListBox>(catalog, "Products");
        Wait(() => products.Items.Count == 1 && products.Items[0]?.ToString()?.Contains("AirPods 4 (ANC)") == true,
            "local AirPods ANC variant lookup by model number");
        products.SelectedIndex = 0;
        Require(Get<TextBox>(catalog, "Model").Text?.Contains("AirPods 4 (ANC)") == true,
            "The exact Apple variant becomes the editable profile.");
        Capture(catalog, args, "studio-catalog-apple.png");
        Click(catalog, Get<Button>(catalog, "Cancel"));
        Wait(() => !window.OwnedWindows.Contains(catalog), "close catalog without changes");
        Require(Get<TextBlock>(window, "HeadphoneName").Text?.Contains("AirPods") != true, "Cancel preserves the original profile.");

        Get<Slider>(window, "OutputGain").Value = 2;
        Click(window, Get<Button>(window, "EqTab"));
        Click(window, add);
        int beforeReset = bands.Items.Count;
        Invoke(Get<Button>(window, "ResetButton"));
        Wait(() => window.OwnedWindows.Any(dialog => dialog.Title == "Сброс эквалайзера"), "reset confirmation");
        var reset = window.OwnedWindows.Single(dialog => dialog.Title == "Сброс эквалайзера");
        Click(reset, DialogButton(reset, "Отмена"));
        Wait(() => !window.OwnedWindows.Contains(reset), "cancel reset");
        Require(Get<Slider>(window, "OutputGain").Value == 2 && bands.Items.Count == beforeReset, "Cancel leaves bands and output level unchanged.");
        Invoke(Get<Button>(window, "ResetButton"));
        Wait(() => window.OwnedWindows.Any(dialog => dialog.Title == "Сброс эквалайзера"), "reopened reset confirmation");
        reset = window.OwnedWindows.Single(dialog => dialog.Title == "Сброс эквалайзера");
        Click(reset, DialogButton(reset, "Сбросить"));
        Wait(() => bands.Items.Count == 3 && Get<Slider>(window, "OutputGain").Value == 2, "confirmed reset preserves shared output gain");

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Dispatcher.UIThread.RunJobs();
        Require(graph.Bounds.Width > 200 && add.Bounds.Width > 17, "The minimum layout retains the editable graph and add icon.");
        Capture(window, args, "studio-compact.png");

        window.Close();
        Wait(() => fixture.Disposed, "window close");
        CheckInstallerChoice();
        CheckQuickEq(args);
        CheckFailedComparisonRestore();
        PresentationChecks.Run(args);
        HeadphoneDialogChecks.Run(args);
        Console.WriteLine("PASS Studio window: vector actions, graph input, Undo, gain/room apply and retry, A/B, disconnect/reconnect, profile separation, AirPods catalog, reset, installer GUID selection and compact render.");
        return 0;
    }

    private static void CheckPresentation(StudioWindow window, Fixture fixture, string[] args)
    {
        var outputs = Get<ComboBox>(window, "Outputs");
        var band = Get<ComboBox>(window, "BandBox");
        var graph = Get<Control>(window, "Graph");
        var profile = Get<Button>(window, "ProfileButton");
        var title = Get<TextBlock>(window, "EqualizerTitle");
        var legend = Get<TextBlock>(window, "PlotInfo");
        var room = Get<ComboBox>(window, "RoomBox");
        var input = Get<TextBox>(window, "FrequencyInput");
        int selectedBand = band.SelectedIndex;
        double width = window.Width;
        double height = window.Height;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Dispatcher.UIThread.RunJobs();

        var snapshot = fixture.Applied[Usb];

        Get<MenuItem>(window, "PresentationAction").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(() => window.OwnedWindows.OfType<PresentationDialog>().Any(), "language and appearance from the application menu");
        var dialog = window.OwnedWindows.OfType<PresentationDialog>().Single();
        Get<ComboBox>(dialog, "LanguageBox").SelectedItem = UiLanguage.Options.Single(language => language.Code == "zh-Hans");
        Require(UiLanguage.Language == "zh-Hans", "Settings previews the selected language.");
        Invoke(Get<Button>(dialog, "CancelButton"));
        Wait(() => !window.OwnedWindows.Contains(dialog) && UiLanguage.Language == "ru-RU", "cancel language preview");

        foreach (var language in UiLanguage.Options)
        {
            window.ApplyPresentation(new(language.Code));
            Dispatcher.UIThread.RunJobs();
            Require(outputs.SelectedIndex == 0 && band.SelectedIndex == selectedBand &&
                fixture.Preview == (Usb, ComparisonMode.WithoutRoom) && ReferenceEquals(snapshot, fixture.Applied[Usb]),
                $"Language switch {language.Code} preserves selected band, applied audio and A/B.");
            Require(title.Text == UiLanguage.Text("Studio.Equalizer") &&
                ToolTip.GetTip(Get<Button>(window, "AddButton"))?.ToString() == UiLanguage.Text("Studio.AddBandTip"),
                $"Labels and tooltips switch to {language.Code} in the existing window.");
            Point graphTop = LocalPoint(window, graph, default);
            Point titleBottom = LocalPoint(window, title, new(0, title.Bounds.Height));
            Point legendTop = LocalPoint(window, legend, default);
            Require(titleBottom.Y <= graphTop.Y && graphTop.Y + graph.Bounds.Height <= legendTop.Y &&
                LocalPoint(window, input, default).Y >= legendTop.Y && graph.Bounds.Width > window.MinWidth - 60,
                $"The EQ inspector clears the plot and legend in {language.Code}.");
            Capture(window, args, $"studio-eq-{language.Code}.png");
            Click(window, Get<Button>(window, "HomeTab"));
            foreach (Control element in new Control[] { profile, room, Get<Button>(window, "CompareAfter"), Get<Button>(window, "ProcessButton") })
            {
                var point = LocalPoint(window, element, default);
                Require(element.IsEffectivelyVisible && point.X >= 0 && point.Y >= 0 &&
                    point.X + element.Bounds.Width <= window.Bounds.Width + 1 && point.Y + element.Bounds.Height <= window.Bounds.Height + 1,
                    $"{element.Name} remains available at minimum size in {language.Code}");
            }
            Capture(window, args, $"studio-room-{language.Code}.png");
            Click(window, Get<Button>(window, "EqTab"));
        }
        window.ApplyPresentation(new("ru-RU"));
        window.Width = width;
        window.Height = height;
        Dispatcher.UIThread.RunJobs();
        Console.WriteLine("PASS Sound and EQ at minimum size in three locales preserve the active audio and A/B session.");
    }

    private static void CheckQuickEq(string[] args)
    {
        var fixture = new Fixture([Dac]);
        var correction = HeadphonePresets.OfflinePresets()[4] with { StrengthPercent = 40 };
        var headphones = new HeadphoneProfile(HeadphonePresets.DemoModel, 16, null, HeadphoneDriverType.Dynamic,
            HeadphonePads.Stock, 4, 4, correction, HeadphonePresets.DemoProductId, correction.Id);
        var settings = new DirectEffectSettings(Spatial: false, Crossfeed: true, GainDb: -3, DepthPercent: 79,
            UsePostProcessingGain: true, HeadphoneCorrection: correction, HeadphoneBassDb: 1);
        fixture.Applied[Usb] = settings;
        var window = new StudioWindow(fixture, new(Output: Usb, EffectProfiles: new() { [Usb] = settings },
            HeadphoneProfiles: new() { [Usb] = headphones }), _ => { });
        window.ApplyPresentation(new("ru-RU"));
        window.Show();
        var quick = Get<Grid>(window, "QuickPanel");
        var room = Get<ComboBox>(window, "RoomBox");
        Wait(() => quick.IsEffectivelyVisible && room.SelectedIndex == 3, "Crossfeed quick controls");
        Require(!Get<Grid>(window, "DepthControls").IsVisible, "Crossfeed hides ineffective depth.");
        foreach (var language in UiLanguage.Options)
        {
            window.ApplyPresentation(new(language.Code));
            Dispatcher.UIThread.RunJobs();
            Capture(window, args, $"sound-{language.Code}.png");
        }
        window.ApplyPresentation(new("ru-RU"));
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
        {
            window.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No scaled frame.");
            Require(Math.Abs(frame.PixelSize.Width - window.Bounds.Width * scale) <= 1, $"Rendered {scale} scale.");
            foreach (Control control in new Control[] { quick, room, Get<Control>(window, "ProfileButton"),
                         Get<Control>(window, "CompareBefore"), Get<Control>(window, "OutputGain"), Get<Control>(window, "EqTab") })
            {
                var point = LocalPoint(window, control, default);
                Require(control.IsEffectivelyVisible && point.X >= -1 && point.Y >= -1 &&
                    point.X + control.Bounds.Width <= window.Bounds.Width + 1 &&
                    point.Y + control.Bounds.Height <= window.Bounds.Height + 1, $"{control.Name} fits {scale} scale.");
            }
            if (args.Length != 0 && scale is 1.25 or 2.0)
                Capture(window, args, $"scale-{scale * 100}.png");
        }
        window.SetRenderScaling(1.0);
        Dispatcher.UIThread.RunJobs();
        var gainDetails = Get<Button>(window, "LevelDetails");
        Click(window, gainDetails);
        var breakdown = (TextBlock)((Flyout)gainDetails.Flyout!).Content!;
        Require(breakdown.Text?.Contains("−2,7") == true && breakdown.Text.Contains("−2,69") && breakdown.Text.Contains("−8,39"),
            $"The 96 kHz profile and crossfeed fixed trims must match the APO configuration. Observed {breakdown.Text}");
        gainDetails.Flyout.Hide();
        Dispatcher.UIThread.RunJobs();
        Click(window, Get<Button>(window, "CompareBefore"));
        Wait(() => fixture.Preview == (Usb, ComparisonMode.WithoutCrossfeed), "dry Crossfeed");
        Click(window, Get<Button>(window, "CompareAfter"));
        Wait(() => fixture.Preview == (Usb, ComparisonMode.None), "restore Crossfeed");
        Get<Slider>(window, "Strength").Value = 15;
        Get<Slider>(window, "DeepBass").Value = 1.5;
        var bass = quick.GetVisualDescendants().OfType<Slider>().First();
        bass.Value = 2;
        Wait(() => fixture.Applied[Usb] is { HeadphoneCorrection.StrengthPercent: 15, HeadphoneBassDb: 1.5 } fresh &&
            fresh.GetQuickBands()[0].GainDb == 2, "quick controls share one profile and EQ");
        room.SelectedIndex = 1;
        Wait(() => fixture.Applied[Usb] is { Spatial: true, DepthPercent: 79 }, "restored room depth");
        Capture(window, args, "sound-room.png");
        Click(window, Get<Button>(window, "EqTab"));
        var channel = Get<ComboBox>(window, "ChannelBox");
        var gain = Get<TextBox>(window, "BandGainInput");
        Require(gain.Text == "2", "Quick EQ change visible in detailed EQ.");
        channel.SelectedIndex = 1;
        Require(!gain.IsEnabled && Get<ComboBox>(window, "BandBox").ItemCount == 0, "Empty left channel cannot edit common bass.");
        Click(window, Get<Button>(window, "AddButton"));
        gain.Focus();
        gain.Text = "3";
        channel.Focus();
        Wait(() => fixture.Applied[Usb].Bands is [{ Channel: EqChannel.Left, GainDb: 3 }], "left-only gain");
        Require(fixture.Applied[Usb].GetQuickBands()[0].GainDb == 2, "Left-channel edits preserve global bass.");
        channel.SelectedIndex = 0;
        Require(Get<ComboBox>(window, "BandBox").ItemCount == 3, "All channels excludes local bands.");
        foreach (var language in UiLanguage.Options)
        {
            window.ApplyPresentation(new(language.Code));
            Dispatcher.UIThread.RunJobs();
            Capture(window, args, $"equalizer-{language.Code}.png");
        }
        window.ApplyPresentation(new("ru-RU"));
        Click(window, Get<Button>(window, "HomeTab"));
        fixture.Publish([Dac with { Channels = 6, ChannelMask = 63 }]);
        Wait(() => !Get<Grid>(window, "CorrectionRow").IsVisible, "multichannel warning");
        Require(Get<TextBlock>(window, "SceneHint").Text == UiLanguage.Text("Home.Stereo"), "Saved profile is distinguished from active tuning.");
        fixture.Applied[Usb] = fixture.Applied[Usb] with { Spatial = false, HeadphoneCorrection = null, HeadphoneBassDb = 0 };
        fixture.Publish([Dac]);
        Wait(() => Get<Grid>(window, "CorrectionRow").IsVisible && Get<Button>(window, "ApplyButton").IsVisible, "stereo restored");
        Click(window, Get<Button>(window, "ApplyButton"));
        Wait(() => fixture.Applied[Usb] is { Spatial: true, HeadphoneCorrection.StrengthPercent: 15 }, "stereo tuning retained");
        window.Close();
        Wait(() => fixture.Disposed, "quick check close");
        Console.WriteLine("PASS quick EQ, stereo profile, channel isolation, room depth and Crossfeed A/B.");
    }

    private static void CheckFailedComparisonRestore()
    {
        var fixture = new Fixture([Dac, Line]);
        fixture.Applied[Usb] = new(Spatial: true);
        fixture.Applied[Interface] = new(Spatial: false, Crossfeed: true);
        var window = new StudioWindow(fixture, new(Output: Usb), _ => { });
        window.Show();
        Wait(() => Get<Button>(window, "CompareBefore").IsEffectivelyVisible, "A/B available on USB");
        Click(window, Get<Button>(window, "CompareBefore"));
        Wait(() => fixture.Preview == (Usb, ComparisonMode.WithoutRoom), "temporary bypass on A");
        fixture.FailNextRestore = true;
        Get<ComboBox>(window, "Outputs").SelectedIndex = 1;
        Wait(() => Equals(Get<Button>(window, "CompareAfter").Content, UiLanguage.Text("Home.Restore")), "restore retry visible on B");
        Require(fixture.Preview == (Usb, ComparisonMode.WithoutRoom), "Restore failure remains visible.");
        Click(window, Get<Button>(window, "CompareAfter"));
        Wait(() => fixture.Preview == (Usb, ComparisonMode.None), "retry restores A rather than changing B");
        Click(window, Get<Button>(window, "CompareBefore"));
        Wait(() => fixture.Preview == (Interface, ComparisonMode.WithoutCrossfeed), "B becomes available for comparison");
        window.Close();
        Wait(() => fixture.Disposed && fixture.Preview == (Interface, ComparisonMode.None), "closing restores B");
        Console.WriteLine("PASS failed A/B restore retains output identity across a switch and retry.");
    }

    private static void CheckInstallerChoice()
    {
        var fixture = new Fixture([Dac]);
        string? selected = null;
        var window = new StudioWindow(fixture, new(Output: Usb), state => selected = state.Output);
        window.ActivateFrom(["--output-guid", LineGuid.ToString("B")]);
        window.Show();
        var outputs = Get<ComboBox>(window, "Outputs");
        var status = Get<TextBlock>(window, "StatusLine");
        Wait(() => status.Text?.Contains("выбранный при установке", StringComparison.Ordinal) == true, "absent installer GUID status");
        Require(outputs.SelectedIndex < 0 && selected is null && fixture.Applied.Count == 0,
            "An absent installer target never falls back to the default device.");
        fixture.Publish([Dac, Line, Line with { Id = "ambiguous-pair" }]);
        Wait(() => outputs.Items.Count == 3, "duplicate installer GUID enumeration");
        Require(outputs.SelectedIndex < 0 && selected is null, "Duplicate installer GUIDs remain ambiguous.");
        fixture.Publish([Dac, Line]);
        Wait(() => selected == Interface, "unique installer GUID with an opaque endpoint ID");
        Require(outputs.SelectedIndex == 1 && fixture.Applied.Count == 0, "A unique installer choice selects only its profile.");
        window.Close();
        Wait(() => fixture.Disposed, "close the installer selection window");
    }

    private static T Get<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing control {name}.");

    private static Button DialogButton(Window window, string label) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, label));

    private static void Invoke(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Point LocalPoint(Window window, Control control, Point point) =>
        control.TranslatePoint(point, window) ?? throw new InvalidOperationException("The control has no window transform.");

    private static void Click(Window window, Control control)
    {
        var point = LocalPoint(window, control, new(control.Bounds.Width / 2, control.Bounds.Height / 2));
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Capture(Window window, string[] arguments, string file)
    {
        if (arguments is not [var directory]) return;
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No image rendered.");
        Directory.CreateDirectory(directory);
        bitmap.Save(Path.Combine(directory, file), new PngBitmapEncoderOptions());
    }

    internal static void Wait(Func<bool> condition, string step)
    {
        Dispatcher.UIThread.RunJobs();
        if (condition()) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (condition()) limit.Cancel();
        };
        timer.Start();
        try { Dispatcher.UIThread.MainLoop(limit.Token); }
        finally { timer.Stop(); }
        if (!condition()) throw new TimeoutException(step);
    }

    private static void Require(bool expected, string assertion)
    {
        if (!expected) throw new InvalidOperationException(assertion);
    }

    private sealed class Fixture(OutputDevice[] outputs) : IAudioPlatform, IAudioComparison
    {
        public event Action? OutputsChanged;
        public Dictionary<string, DirectEffectSettings> Applied { get; } = new();
        public (string Id, ComparisonMode Mode)? Preview { get; private set; }
        public bool Disposed { get; private set; }
        public bool FailNextApply { get; set; }
        public bool FailNextRestore { get; set; }

        public Action? BeforeReadOutputs { get; set; }
        public Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default)
        {
            BeforeReadOutputs?.Invoke();
            BeforeReadOutputs = null;
            return Task.FromResult<IReadOnlyList<OutputDevice>>(outputs);
        }

        public Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default) =>
            Task.FromResult(new EffectStatus(outputs.Any(item => item.Id == outputId), Applied.GetValueOrDefault(outputId), "Fixture")
                { Connection = Applied.ContainsKey(outputId) ? EffectConnection.Configured : EffectConnection.Disabled });

        public Task ApplyAsync(string outputId, DirectEffectSettings? settings, CancellationToken cancellation = default)
        {
            if (FailNextApply)
            {
                FailNextApply = false;
                return Task.FromException(new InvalidOperationException("Fixture write rejected"));
            }
            if (settings is null) Applied.Remove(outputId);
            else Applied[outputId] = settings;
            return Task.CompletedTask;
        }

        public Task CompareAsync(string outputId, ComparisonMode mode, CancellationToken cancellation = default)
        {
            if (mode == ComparisonMode.None && FailNextRestore)
            {
                FailNextRestore = false;
                return Task.FromException(new IOException("Locked output"));
            }
            Preview = (outputId, mode);
            return Task.CompletedTask;
        }

        public void Publish(OutputDevice[] devices)
        {
            outputs = devices;
            OutputsChanged?.Invoke();
        }

        public void Dispose() => Disposed = true;
    }
}
