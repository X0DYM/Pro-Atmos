using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ProAtmos.Core;
using ProAtmos.Media;
using ProAtmos.Verification;
using static ProAtmos.Localization.UiLanguage;
#if WINDOWS
using ProAtmos.Audio;
#endif

namespace ProAtmos.Desktop;

internal sealed partial class OutputTools : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly IAudioPlatform platform = null!;
    private readonly OutputDevice? output;
    private Task pending = Task.CompletedTask;
    private Task playbackEnded = Task.CompletedTask;
    private Process? playback;
    private bool busy;

    public static async Task ShowAsync(Window owner, IAudioPlatform platform, OutputDevice? output,
        bool mediaPage = false, Func<string, CancellationToken, Task<OutputSignal>>? readSignal = null)
    {
        var dialog = new OutputTools(platform, output, mediaPage, readSignal ?? ReadSignalAsync);
        try { await dialog.ShowDialog(owner); }
        finally
        {
            dialog.lifetime.Cancel();
            await dialog.pending;
            try { await dialog.StopPlaybackAsync(); }
            finally { dialog.lifetime.Dispose(); }
        }
    }

    public OutputTools() => InitializeComponent();

    private OutputTools(IAudioPlatform platform, OutputDevice? output, bool mediaPage,
        Func<string, CancellationToken, Task<OutputSignal>> readSignal) : this()
    {
        this.platform = platform;
        this.readSignal = readSignal;
        this.output = output;
        Title = Text(mediaPage ? "Tools.Player.Title" : "Tools.Diagnostics.Title");
        EndpointId.Text = output?.Id ?? Text("Tools.Unavailable");
        DiagnosticTabs.IsVisible = Refresh.IsVisible = !mediaPage;
        MediaPage.IsVisible = mediaPage;
        PlayerMode.ItemsSource = new[] { Text("Tools.Player.System"), Text("Tools.Player.Headphones"),
            Text("Tools.Player.Speakers") };
        PlayerMode.SelectedIndex = 0;
        Observe.IsVisible = false;
        Exclusive.IsVisible = OperatingSystem.IsWindows();
        Play.Click += (_, _) => Run(OpenFileAsync);
        Stop.Click += (_, _) => Run(StopPlaybackAsync);
        Refresh.Click += (_, _) => Run(ReadReportAsync);
        MeasureSignal.Click += (_, _) => Run(() => ReadReportAsync(measure: true));
#if WINDOWS
        Observe.IsVisible = platform is WindowsAudioPlatform;
        Observe.Click += (_, _) => Run(() => ReadReportAsync(observeCodec: true));
#endif
        DiagnosticTabs.SelectionChanged += (_, _) => ShowOutputTitle();
        ShowOutputTitle();
        Copy.Click += (_, _) => Run(CopyReportAsync);
        Export.Click += (_, _) => Run(ExportReportAsync);
        CloseTools.Click += (_, _) => Close();
        KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                Close();
            }
        };
        Opened += (_, _) =>
        {
            if (mediaPage)
                Status.Text = Text(output?.IsAvailable == true ? "Tools.Player.ChooseFile" : "Tools.Player.ConnectOutput");
            else
            {
                if (output is not null) platform.OutputsChanged += OutputsChanged;
                Run(ReadReportAsync);
            }
        };
        Closed += (_, _) =>
        {
            if (!mediaPage && output is not null) platform.OutputsChanged -= OutputsChanged;
            lifetime.Cancel();
        };
        UpdateButtons();
    }

    private void Run(Func<Task> action)
    {
        if (!busy && !lifetime.IsCancellationRequested)
            pending = RunAsync(action);
    }

    private async Task RunAsync(Func<Task> action)
    {
        busy = true;
        UpdateButtons();
        try { await action(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested || refreshPending) { }
        catch (Exception error) { Status.Text = MediaPage.IsVisible ? error.Message : Text("Check.ActionFailed"); }
        finally
        {
            busy = false;
            if (!lifetime.IsCancellationRequested)
            {
                UpdateButtons();
                if (refreshPending)
                    Dispatcher.UIThread.Post(RefreshIfNeeded);
            }
        }
    }

    private void UpdateButtons()
    {
        Refresh.IsEnabled = !busy && output is not null;
        Play.IsEnabled = !busy && output is not null;
        MeasureSignal.IsEnabled = Observe.IsEnabled = !busy && canProbe;
        Stop.IsEnabled = !busy && playback is not null;
        Copy.IsEnabled = !busy && !string.IsNullOrEmpty(SupportPreview.Text);
        Export.IsEnabled = !busy && !string.IsNullOrEmpty(ReportText.Text);
    }

    private async Task CopyReportAsync()
    {
        if (SupportPreview.Text is not { Length: > 0 } preview) return;
        var clipboard = Clipboard ?? throw new InvalidOperationException(Text("Tools.Report.ClipboardUnavailable"));
        await clipboard.SetTextAsync(preview);
        Status.Text = Text("Tools.Report.Copied");
    }

    private async Task ExportReportAsync()
    {
        using var selected = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Text("Tools.Report.Save"), SuggestedFileName = "Pro-Atmos.txt", DefaultExtension = "txt",
            FileTypeChoices = [LocalizedFileType(FilePickerFileTypes.TextPlain, "Tools.FileType.Text")]
        });
        if (selected is null) return;
        string path = selected.TryGetLocalPath() ?? throw new IOException(Text("Tools.Report.LocalFolder"));
        string staging = Path.Combine(Path.GetDirectoryName(path)!, $".pro-atmos-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(staging, ReportText.Text, Encoding.UTF8, lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
        Status.Text = Text("Tools.Report.Saved");
    }

    private async Task OpenFileAsync()
    {
        if (output is null) return;
        var chosen = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Text("Tools.Player.OpenTitle"), AllowMultiple = false, FileTypeFilter = [new FilePickerFileType(Text("Tools.FileType.Media"))
            {
                Patterns = ["*.mkv", "*.mp4", "*.m4v", "*.mov", "*.webm", "*.wav", "*.flac", "*.mp3", "*.m4a",
                    "*.ogg", "*.opus", "*.aac", "*.eac3", "*.ac3", "*.thd", "*.mlp", "*.iamf"]
            }, LocalizedFileType(FilePickerFileTypes.All, "Tools.FileType.All")]
        });
        if (chosen.Count == 0) return;
        using var selected = chosen[0];
        var file = selected.TryGetLocalPath() ?? throw new IOException(Text("Tools.Player.LocalFile"));
        var token = lifetime.Token;
        bool allowDownload = !LocalPlayer.IsInstalled;
        if (allowDownload && !await ConfirmationDialog.ShowAsync(this, Text("Tools.Player.SetupTitle"),
                Text("Tools.Player.SetupPrompt"), Text("Tools.Player.SetupDownload")))
        {
            Status.Text = Text("Tools.Player.ChooseFile");
            return;
        }
        token.ThrowIfCancellationRequested();
        Status.Text = Text("Tools.Player.Checking");
        var progress = new Progress<string>(message => { if (!lifetime.IsCancellationRequested) Status.Text = message; });
        await LocalPlayer.EnsureInstalledAsync(progress, token, allowDownload);
        var live = (await platform.GetOutputsAsync(token)).FirstOrDefault(d => d.Id == output.Id && d.IsAvailable)
            ?? throw new IOException(Text("Tools.Player.OutputDisconnected"));
        var outputs = await LocalPlayer.ListOutputsAsync(token);
#if WINDOWS
        var exact = MoviePlayer.WasapiDeviceId(live.Id);
        var device = outputs.FirstOrDefault(d => string.Equals(d.Id, exact, StringComparison.OrdinalIgnoreCase));
#else
        var device = outputs.FirstOrDefault(d => d.Id == "pipewire/" + live.Id) ??
            outputs.FirstOrDefault(d => d.Id == "pulse/" + live.Id);
#endif
        if (device is null) throw new IOException(Text("Tools.Player.OutputNotFound"));
        var mode = PlayerMode.SelectedIndex switch
        {
            1 => MovieMode.Spatial, 2 => MovieMode.Speakers, _ => MovieMode.SpeakerDirect
        };
        string? rendered = null;
        try
        {
            if (mode == MovieMode.Spatial && OfflineRender.IsMultichannelWave(file))
            {
                Status.Text = Text("Tools.Player.Rendering");
                rendered = Path.Combine(Directory.CreateTempSubdirectory("proatmos-media-").FullName, "headphones.wav");
                await Task.Run(() => OfflineRender.Run(file, rendered, token), token);
                mode = MovieMode.Bypass;
            }
            await StopPlaybackAsync();
            token.ThrowIfCancellationRequested();
            PlayerLog.Text = rendered is null ? "" : Text("Tools.Player.Rendered") + Environment.NewLine;
            Process? session = null;
            session = LocalPlayer.Play(rendered ?? file, device.Id, Exclusive.IsChecked == true,
                line => Dispatcher.UIThread.Post(() =>
                {
                    if (lifetime.IsCancellationRequested || session is null || playback != session) return;
                    var existing = PlayerLog.Text ?? "";
                    if (existing.Length > 12000) existing = existing[^6000..];
                    PlayerLog.Text = existing + line + Environment.NewLine;
                }), mode, speakerChannels: live.Channels, speakerMask: live.ChannelMask);
            playback = session;
            Status.Text = $"{Path.GetFileName(file)} · {live.Name}";
            playbackEnded = WatchPlaybackAsync(session, rendered);
            rendered = null;
        }
        finally { RemoveRendered(rendered); }
    }

    private static FilePickerFileType LocalizedFileType(FilePickerFileType original, string key) =>
        new(Text(key))
        {
            Patterns = original.Patterns,
            MimeTypes = original.MimeTypes,
            AppleUniformTypeIdentifiers = original.AppleUniformTypeIdentifiers
        };

    private static void RemoveRendered(string? path)
    {
        if (path is null) return;
        File.Delete(path);
        Directory.Delete(Path.GetDirectoryName(path)!);
    }

    private async Task WatchPlaybackAsync(Process session, string? rendered)
    {
        try
        {
            await session.WaitForExitAsync();
            if (playback == session && !lifetime.IsCancellationRequested)
                Status.Text = session.ExitCode == 0 ? Text("Tools.Player.Finished") : Text("Tools.Player.ExitCode", session.ExitCode);
        }
        catch (Exception error) { if (!lifetime.IsCancellationRequested) Status.Text = error.Message; }
        finally
        {
            if (playback == session) playback = null;
            session.Dispose();
            try { RemoveRendered(rendered); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!lifetime.IsCancellationRequested) Status.Text = Text("Tools.Player.RemoveTemporaryFailed", error.Message);
            }
            if (!lifetime.IsCancellationRequested) UpdateButtons();
        }
    }

    private async Task StopPlaybackAsync()
    {
        if (playback is not { } session) return;
        var ended = playbackEnded;
        try
        {
            if (OperatingSystem.IsWindows() && !session.HasExited && session.CloseMainWindow())
                await Task.WhenAny(ended, Task.Delay(600));
            if (!ended.IsCompleted && !session.HasExited) session.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (playback != session || ended.IsCompleted) { }
        await ended;
        if (!lifetime.IsCancellationRequested) Status.Text = Text("Tools.Player.Stopped");
    }
}
