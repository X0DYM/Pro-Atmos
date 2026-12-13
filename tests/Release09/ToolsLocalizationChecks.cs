using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProAtmos.Core;
using ProAtmos.Desktop;
using ProAtmos.Direct;
using ProAtmos.Localization;

internal static class ToolsLocalizationChecks
{
    internal static void Run(string[] args)
    {
        string previous = UiLanguage.Language;
        var graph = new EqualizerGraph();
        using var platform = new DisconnectedPlatform();
        var owner = new Window { Content = graph };
        owner.Show();
        try
        {
            CheckLanguage("ru-RU", "График эквалайзера", "Добавить полосу", "Выберите выход на главном экране.",
                "Диагностика выхода", "Копировать отчёт", "Файловый плеер", "Системный звук", "Подготовить плеер", "Скачать и открыть");
            CheckLanguage("en-US", "Equalizer graph", "Add band", "Choose an output in the main window.",
                "Output diagnostics", "Copy report", "File player", "System audio", "Set up the player", "Download and open");
            CheckLanguage("zh-Hans", "均衡器曲线", "添加频段", "请在主窗口选择输出设备。",
                "输出设备诊断", "复制报告", "文件播放器", "系统音频", "设置播放器", "下载并打开");
        }
        finally
        {
            owner.Close();
            UiLanguage.Set(previous);
        }
        Console.WriteLine("PASS Live graph and modal tools labels in Russian, English and Simplified Chinese.");
        Console.WriteLine("PASS Separate connection and signal states, hotplug cancellation, private local details and safe preview clipboard.");

        void CheckLanguage(string language, string graphName, string add, string missingOutput,
            string diagnosticsTitle, string copy, string playerTitle, string playerMode, string setupTitle, string download)
        {
            UiLanguage.Set(language);
            Dispatcher.UIThread.RunJobs();
            Require(AutomationProperties.GetName(graph) == graphName &&
                Equals(graph.ContextMenu?.Items.OfType<MenuItem>().Single().Header, add), language, "live graph labels");

            var diagnostics = OutputTools.ShowAsync(owner, platform, null);
            Checks.Wait(() => owner.OwnedWindows.OfType<OutputTools>().Any(), "diagnostics dialog is visible");
            var dialog = owner.OwnedWindows.OfType<OutputTools>().Single();
            Dispatcher.UIThread.RunJobs();
            Require(dialog.Title == diagnosticsTitle && Equals(dialog.FindControl<Button>("Copy")?.Content, copy) &&
                dialog.FindControl<TextBlock>("Status")?.Text == missingOutput, language, "diagnostics dialog");
            dialog.Close();
            Checks.Wait(() => diagnostics.IsCompleted, "diagnostics closes after report cancellation");
            diagnostics.GetAwaiter().GetResult();

            CheckDiagnostics(owner, language, args);

            var player = OutputTools.ShowAsync(owner, platform, null, mediaPage: true);
            Checks.Wait(() => owner.OwnedWindows.OfType<OutputTools>().Any(), "file player is visible");
            dialog = owner.OwnedWindows.OfType<OutputTools>().Single();
            Dispatcher.UIThread.RunJobs();
            Require(dialog.Title == playerTitle && Equals(dialog.FindControl<ComboBox>("PlayerMode")?.SelectedItem, playerMode),
                language, "file player");
            dialog.Close();
            Checks.Wait(() => player.IsCompleted, "file player closes without active playback");
            player.GetAwaiter().GetResult();

            foreach (bool accept in new[] { false, true })
            {
                var confirmation = ConfirmationDialog.ShowAsync(owner, UiLanguage.Text("Tools.Player.SetupTitle"),
                    UiLanguage.Text("Tools.Player.SetupPrompt"), UiLanguage.Text("Tools.Player.SetupDownload"));
                var prompt = owner.OwnedWindows.OfType<Window>().Single();
                var buttons = prompt.GetVisualDescendants().OfType<Button>().ToArray();
                var cancel = buttons.Single(button => button.IsCancel);
                var downloadButton = buttons.Single(button => Equals(button.Content, download));
                Require(prompt.Title == setupTitle && cancel.IsDefault && !downloadButton.IsDefault, language, "player setup");
                (accept ? downloadButton : cancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Checks.Wait(() => confirmation.IsCompleted, "player setup closes after choosing an action");
                Require(confirmation.GetAwaiter().GetResult() == accept, language, "player setup result");
            }
        }
    }

    private static readonly OutputDevice Personal = new("id-{FB657CB8-9525-4A5E-8DCE-9BA80F6E6573}",
        "AirPods – UserName", 96000, 2, 3, Detail: @"C:\\Users\\UserName\\private-file.txt");

    private static void CheckDiagnostics(Window owner, string language, string[] args)
    {
        using var platform = new OutputFixture();
        int reads = 0;
        var delayed = new TaskCompletionSource<OutputSignal>(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = OutputTools.ShowAsync(owner, platform, Personal, readSignal: (id, token) =>
        {
            Require(id == Personal.Id, language, "selected output");
            return ++reads switch
            {
                1 => Task.FromResult(OutputSignal.Detected),
                2 => Task.FromResult(OutputSignal.NotDetected),
                4 => Task.FromResult(OutputSignal.Detected),
                5 => throw new IOException($"PRIVATE {Personal.Detail}"),
                _ => delayed.Task.WaitAsync(token)
            };
        });
        var dialog = owner.OwnedWindows.OfType<OutputTools>().Single();
        var action = dialog.FindControl<Button>("MeasureSignal")!;
        var tabs = dialog.FindControl<TabControl>("DiagnosticTabs")!;
        var effect = dialog.FindControl<TextBlock>("EffectState")!;
        var signal = dialog.FindControl<TextBlock>("SignalState")!;
        var local = dialog.FindControl<TextBox>("ReportText")!;
        Dispatcher.UIThread.RunJobs();
        Require(!action.IsEnabled && reads == 0 &&
            CheckSupportClipboard(dialog).Contains(UiLanguage.Text("Check.Disconnected")), language, "disconnected output");

        tabs.SelectedIndex = 0;
        platform.Publish(true, EffectConnection.Configured);
        Dispatcher.UIThread.RunJobs();
        Require(action.IsEnabled && effect.Text == UiLanguage.Text("Check.Configured") && reads == 0 &&
            signal.Text == UiLanguage.Text("Check.Unchecked"), language, "connection alone never implies signal");
        Require(local.Text!.Contains("UserName") && local.Text.Contains("PRIVATE") && !local.Text.Contains(Personal.Id), language, "local details retained");
        ClickMeasure();
        Require(signal.Text == UiLanguage.Text("Check.Detected"), language, "active output");
        Capture("check");
        var connected = CheckSupportClipboard(dialog);
        Require(connected.Contains(UiLanguage.Text("Tools.Endpoint.MixerRate", 96000)) &&
            connected.Contains(UiLanguage.Text("Tools.Endpoint.MixerChannels", 2)) &&
            connected.Contains(UiLanguage.Text("Check.Unverified")), language, "safe format and confidence");
        Capture("support");

        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        tabs.SelectedIndex = 0;
        platform.Publish(true, EffectConnection.Invalid);
        Dispatcher.UIThread.RunJobs();
        ClickMeasure();
        Require(signal.Text == UiLanguage.Text("Check.NotDetected") && effect.Text == UiLanguage.Text("Check.Invalid"),
            language, "silence and damaged configuration");
        Capture("compact");
        Require(action.IsEffectivelyVisible, language, "signal action at minimum size");
        tabs.SelectedIndex = 2;
        Capture("details");
        tabs.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        ClickMeasure();
        Require(!action.IsEnabled && reads == 3, language, "observation in progress");
        platform.Publish(false);
        Checks.Wait(() => !string.IsNullOrEmpty(dialog.FindControl<TextBox>("SupportPreview")!.Text), "refresh after removal");
        Require(!action.IsEnabled && signal.Text == UiLanguage.Text("Check.Unchecked"), language, "removal clears signal");
        platform.Publish(true, EffectConnection.Disabled);
        Dispatcher.UIThread.RunJobs();
        Require(effect.Text == UiLanguage.Text("Check.Disabled") &&
            signal.Text == UiLanguage.Text("Check.Unchecked"), language, "same-ID reconnect clears stale result");
        ClickMeasure();
        var bypass = CheckSupportClipboard(dialog);
        Require(bypass.Contains(UiLanguage.Text("Check.Disabled")) && bypass.Contains(UiLanguage.Text("Check.Detected"))
            && bypass.Contains(UiLanguage.Text("Check.Unverified")), language, "signal with the effect bypassed");
        tabs.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        ClickMeasure();
        Require(effect.Text == UiLanguage.Text("Check.Disabled") &&
            signal.Text == UiLanguage.Text("Check.Unavailable") && local.Text!.Contains("PRIVATE") &&
            CheckSupportClipboard(dialog).Contains(UiLanguage.Text("Check.Unavailable")), language, "failed probe");
        tabs.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        ClickMeasure();
        dialog.Close();
        Checks.Wait(() => task.IsCompleted, "closing dialog cancels output capture");
        task.GetAwaiter().GetResult();
        Require(!platform.HasSubscribers, language, "no stale device subscription");

        void ClickMeasure()
        {
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        void Capture(string page)
        {
            if (args is not [var directory]) return;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Directory.CreateDirectory(directory);
            using var bitmap = dialog.CaptureRenderedFrame() ?? throw new InvalidOperationException("No diagnostics frame.");
            bitmap.Save(Path.Combine(directory, $"diagnostics-{page}-{language}.png"), new PngBitmapEncoderOptions());
        }
    }

    private static string CheckSupportClipboard(OutputTools dialog)
    {
        var preview = dialog.FindControl<TextBox>("SupportPreview")?.Text;
        Require(!string.IsNullOrEmpty(preview) && preview.Contains("Pro-Atmos") &&
            !preview.Contains(Personal.Id) && !preview.Contains("AirPods") && !preview.Contains("UserName") &&
            !preview.Contains("private-file") && !preview.Contains("PRIVATE"), UiLanguage.Language, "safe report preview");
        dialog.FindControl<TabControl>("DiagnosticTabs")!.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Require(dialog.FindControl<TextBlock>("OutputName")!.Text == UiLanguage.Text("Check.Preview"),
            UiLanguage.Language, "safe support heading");
        dialog.FindControl<Button>("Copy")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var read = dialog.Clipboard!.TryGetTextAsync();
        Checks.Wait(() => read.IsCompleted, "reading headless clipboard");
        Require(read.GetAwaiter().GetResult() == preview, UiLanguage.Language, "clipboard exactly matches the safe preview");
        return preview!;
    }

    private sealed class OutputFixture : IAudioPlatform
    {
        private bool present;
        private EffectConnection connection;
        public event Action? OutputsChanged;
        internal bool HasSubscribers => OutputsChanged is not null;
        internal void Publish(bool available, EffectConnection state = EffectConnection.Unknown)
        {
            present = available;
            connection = state;
            OutputsChanged?.Invoke();
        }

        public Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyList<OutputDevice>>(present ? [Personal] : []);
        public Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default)
        {
            if (!present || outputId != Personal.Id) throw new InvalidOperationException("Wrong output.");
            return Task.FromResult(new EffectStatus(true, new(), $"PRIVATE {Personal.Id}") { Connection = connection });
        }
        public Task ApplyAsync(string outputId, DirectEffectSettings? settings, CancellationToken cancellation = default) =>
            throw new InvalidOperationException("Diagnostics must never change settings.");
        public void Dispose() { }
    }

    private static void Require(bool condition, string language, string feature)
    {
        if (!condition)
            throw new InvalidOperationException($"Expected {language} labels in {feature}.");
    }

    private sealed class DisconnectedPlatform : IAudioPlatform
    {
        public event Action? OutputsChanged { add { } remove { } }
        public Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default) =>
            throw new InvalidOperationException("The dialogs have no output selected.");
        public Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default) =>
            throw new InvalidOperationException("The dialogs have no output selected.");
        public Task ApplyAsync(string outputId, DirectEffectSettings? settings, CancellationToken cancellation = default) =>
            throw new InvalidOperationException("Tool localization must not change audio settings.");
        public void Dispose() { }
    }
}
