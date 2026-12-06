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
    private static readonly OutputDevice Dac = new(Usb, "USB DAC · 96 кГц", 96000, 2, 3, true,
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
        ToolsLocalizationChecks.Run();

        var fixture = new Fixture([Dac, Line]);
        var preferences = new Preferences(Output: Usb,
            EffectProfiles: new() { [Usb] = new(Spatial: true, DepthPercent: 65) },
            DraftOutputs: [Usb]);
        string? recorded = null;
        var window = new StudioWindow(fixture, preferences, state => recorded = JsonSerializer.Serialize(state));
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
        Capture(window, args, "studio-default.png");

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

        var comparison = Get<MenuItem>(window, "CompareDryRoom");
        comparison.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(() => fixture.Preview == (Usb, ComparisonMode.WithoutRoom), "temporary room comparison");
        Require(ReferenceEquals(applied, fixture.Applied[Usb]), "A/B preserves the applied snapshot.");

        CheckPresentation(window, fixture, args);

        fixture.Publish([Line with { IsDefault = true }]);
        Wait(() => status.Text?.Contains("отключён", StringComparison.OrdinalIgnoreCase) == true, "selected device disconnect state");
        Require(outputs.Items.Count == 2 && outputs.SelectedItem?.ToString()?.Contains("отключён") == true,
            "Disconnected selection is retained and the available endpoint remains selectable.");
        Require(!fixture.Applied.ContainsKey(Interface), "Hotplug does not apply the USB profile to the new default.");
        fixture.Publish([Dac with { IsDefault = false }, Line with { IsDefault = true }]);
        Wait(() => outputs.SelectedIndex == 0 && !outputs.SelectedItem!.ToString()!.Contains("отключён"), "USB reconnection");

        Get<Slider>(window, "OutputGain").Value = 4;
        outputs.SelectedIndex = 1;
        Wait(() => fixture.Preview == (Usb, ComparisonMode.None), "A/B teardown on target change");
        var record = JsonSerializer.Deserialize<Preferences>(recorded ??
            throw new InvalidOperationException("The selected endpoint was not persisted."));
        Require(record?.Output == Interface && record.EffectProfiles?[Usb].GainDb == 4 &&
            fixture.Applied[Usb].GainDb == 4 && !fixture.Applied.ContainsKey(Interface),
            "The persisted selection and USB snapshot remain separate.");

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
        Invoke(Get<Button>(window, "ResetButton"));
        Wait(() => window.OwnedWindows.Any(dialog => dialog.Title == "Сброс эквалайзера"), "reset confirmation");
        var reset = window.OwnedWindows.Single(dialog => dialog.Title == "Сброс эквалайзера");
        Click(reset, DialogButton(reset, "Отмена"));
        Wait(() => !window.OwnedWindows.Contains(reset), "cancel reset");
        Require(Get<Slider>(window, "OutputGain").Value == 2, "Cancel leaves the master level unchanged.");
        Invoke(Get<Button>(window, "ResetButton"));
        Wait(() => window.OwnedWindows.Any(dialog => dialog.Title == "Сброс эквалайзера"), "reopened reset confirmation");
        reset = window.OwnedWindows.Single(dialog => dialog.Title == "Сброс эквалайзера");
        Click(reset, DialogButton(reset, "Сбросить"));
        Wait(() => Get<Slider>(window, "OutputGain").Value == 0, "confirmed reset");

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Dispatcher.UIThread.RunJobs();
        Require(graph.Bounds.Width > 200 && add.Bounds.Width > 17, "The minimum layout retains the editable graph and add icon.");
        Capture(window, args, "studio-compact.png");

        window.Close();
        Wait(() => fixture.Disposed, "window close");
        CheckInstallerChoice();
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
        double classicWidth = graph.Bounds.Width;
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
            foreach (var layout in new[] { StudioLayout.New, StudioLayout.Classic })
            {
                window.ApplyPresentation(new(language.Code, layout));
                Dispatcher.UIThread.RunJobs();
                Require(outputs.SelectedIndex == 0 && band.SelectedIndex == selectedBand &&
                    fixture.Preview == (Usb, ComparisonMode.WithoutRoom) && ReferenceEquals(snapshot, fixture.Applied[Usb]),
                    $"Appearance switch {layout}/{language.Code} preserves selected band, applied audio and A/B.");
                Require(window.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.IsVisible && label.Text == UiLanguage.Text("Studio.Equalizer")) &&
                    ToolTip.GetTip(Get<Button>(window, "AddButton"))?.ToString() == UiLanguage.Text("Studio.AddBandTip"),
                    $"Static labels and tooltips switch to {language.Code} in the existing window.");
                Point graphTop = LocalPoint(window, graph, default);
                Point titleBottom = LocalPoint(window, title, new(0, title.Bounds.Height));
                Point legendTop = LocalPoint(window, legend, default);
                Require(titleBottom.Y <= graphTop.Y && graphTop.Y + graph.Bounds.Height <= legendTop.Y,
                    $"The chart does not obscure the equalizer title or legend in {layout}/{language.Code}.");
                Point profileTop = LocalPoint(window, profile, default);
                Point roomTop = LocalPoint(window, room, default);
                Point bandTop = LocalPoint(window, input, default);
                if (layout == StudioLayout.New)
                    Require(graph.Bounds.Width > classicWidth + 150 && profileTop.Y < graphTop.Y &&
                        bandTop.Y > graphTop.Y + graph.Bounds.Height && roomTop.Y > bandTop.Y,
                        "New layout uses a full-width graph between the profile and band/room controls.");
                else
                    Require(roomTop.X > graphTop.X + graph.Bounds.Width && bandTop.X > graphTop.X + graph.Bounds.Width,
                        "Classic layout uses the right-hand inspector.");
                Capture(window, args, $"studio-{layout.ToString().ToLowerInvariant()}-{language.Code}.png");
            }
        }
        window.ApplyPresentation(new("ru-RU", StudioLayout.Classic));
        window.Width = width;
        window.Height = height;
        Dispatcher.UIThread.RunJobs();
        Console.WriteLine("PASS both layouts at minimum size in three locales without replacing the active audio or A/B session.");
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

        public Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyList<OutputDevice>>(outputs);

        public Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default) =>
            Task.FromResult(new EffectStatus(outputs.Any(item => item.Id == outputId), Applied.GetValueOrDefault(outputId), "Fixture"));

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
