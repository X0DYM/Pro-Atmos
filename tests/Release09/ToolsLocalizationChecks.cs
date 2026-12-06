using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProAtmos.Core;
using ProAtmos.Desktop;
using ProAtmos.Direct;
using ProAtmos.Localization;

internal static class ToolsLocalizationChecks
{
    internal static void Run()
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
