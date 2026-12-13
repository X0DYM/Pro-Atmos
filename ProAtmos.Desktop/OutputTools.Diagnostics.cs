using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Threading;
using ProAtmos.Core;
using static ProAtmos.Localization.UiLanguage;
#if WINDOWS
using ProAtmos.Audio;
using ProAtmos.Diagnostics;
#endif

namespace ProAtmos.Desktop;

internal enum OutputSignal { Unchecked, Detected, NotDetected, Unavailable }

internal readonly record struct OutputCheck(bool? Connected, int Rate, int Channels,
    EffectConnection Connection, OutputSignal Signal)
{
    internal string OutputText => Text(Connected switch
    {
        true => "Check.Ready",
        false => "Check.Disconnected",
        _ => "Check.Unknown"
    });

    internal string EffectText => Text(Connection switch
    {
        EffectConnection.Configured => "Check.Configured",
        EffectConnection.Disconnected => "Check.Detached",
        EffectConnection.Disabled => "Check.Disabled",
        EffectConnection.Invalid => "Check.Invalid",
        EffectConnection.Pending => "Check.Pending",
        _ => "Check.Unknown"
    });

    internal string SignalText => Text(Signal switch
    {
        OutputSignal.Detected => "Check.Detected",
        OutputSignal.NotDetected => "Check.NotDetected",
        OutputSignal.Unavailable => "Check.Unavailable",
        _ => "Check.Unchecked"
    });

    internal string SupportReport()
    {
        var version = typeof(OutputTools).Assembly.GetName().Version!.ToString(3);
        var report = new StringBuilder().AppendLine($"Pro-Atmos {version}")
            .AppendLine($"{Text("Check.Output")} · {OutputText}");
        if (Connected == true)
        {
            if (Rate > 0) report.AppendLine(Text("Tools.Endpoint.MixerRate", Rate));
            if (Channels > 0) report.AppendLine(Text("Tools.Endpoint.MixerChannels", Channels));
        }
        return report.AppendLine($"{Text("Check.Effect")} · {EffectText}")
            .AppendLine($"{Text("Check.Signal")} · {SignalText}")
            .Append(Text("Check.Unverified")).ToString();
    }
}

internal sealed partial class OutputTools
{
    private readonly Func<string, CancellationToken, Task<OutputSignal>> readSignal = ReadSignalAsync;
    private CancellationTokenSource? activeRead;
    private bool canProbe;
    private bool refreshPending;
    private string? currentName;

    private void ShowOutputTitle()
    {
        MeasureSignal.IsVisible = DiagnosticTabs.IsVisible && SummaryTab.IsSelected && output is not null;
        OutputName.Text = SupportTab.IsSelected ? Text("Check.Preview") :
            currentName ?? output?.Name ?? Text("Tools.Endpoint.NoSelection");
        ToolTip.SetTip(OutputName, OutputName.Text);
    }

    private void OutputsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (lifetime.IsCancellationRequested) return;
        refreshPending = true;
        activeRead?.Cancel();
        RefreshIfNeeded();
    });

    private void RefreshIfNeeded()
    {
        if (!refreshPending || busy || lifetime.IsCancellationRequested) return;
        refreshPending = false;
        Run(ReadReportAsync);
    }

    private Task ReadReportAsync() => ReadReportAsync(measure: false);

    private async Task ReadReportAsync(bool measure = false, bool observeCodec = false)
    {
        canProbe = false;
        SupportPreview.Text = ReportText.Text = "";
        OutputState.Text = EffectState.Text = SignalState.Text = Text("Check.Unchecked");
        NextStep.Text = "";
        if (output is null)
        {
            Status.Text = Text("Tools.Endpoint.ChooseOutput");
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeRead = request;
        var token = request.Token;
        try
        {
            Status.Text = Text("Tools.Report.Reading");
            var current = (await platform.GetOutputsAsync(token)).FirstOrDefault(d => d.Id == output.Id);
            token.ThrowIfCancellationRequested();
            currentName = current?.Name;
            ShowOutputTitle();
            var lines = new StringBuilder().AppendLine(currentName ?? output.Name);
            if (current?.IsAvailable != true)
            {
                lines.AppendLine(Text("Tools.Report.Disconnected"));
                ShowCheck(new(false, 0, 0, EffectConnection.Unknown, OutputSignal.Unchecked), lines);
                return;
            }

            canProbe = true;
            OutputState.Text = Text("Check.Ready");
            lines.AppendLine(Text(current.IsDefault ? "Tools.Endpoint.Default" : "Tools.Endpoint.Ready"));
            if (current.SampleRate > 0) lines.AppendLine(Text("Tools.Endpoint.MixerRate", current.SampleRate));
            if (current.Channels > 0) lines.AppendLine(Text("Tools.Endpoint.MixerChannels", current.Channels));
            if (!string.IsNullOrWhiteSpace(current.Detail)) lines.AppendLine(current.Detail);

            EffectConnection connection = EffectConnection.Unknown;
            try
            {
                var status = await platform.GetStatusAsync(current.Id, token);
                connection = status.Connection;
                lines.AppendLine(status.Detail);
            }
            catch (Exception error) when (!token.IsCancellationRequested) { lines.AppendLine(error.Message); }
            token.ThrowIfCancellationRequested();
            var check = new OutputCheck(true, current.SampleRate, current.Channels, connection, OutputSignal.Unchecked);
            EffectState.Text = check.EffectText;
            if (measure)
            {
                Status.Text = SignalState.Text = Text("Check.Listening");
                try { check = check with { Signal = await readSignal(current.Id, token) }; }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    lines.AppendLine(error.Message);
                    check = check with { Signal = OutputSignal.Unavailable };
                }
                token.ThrowIfCancellationRequested();
                SignalState.Text = check.SignalText;
            }
#if WINDOWS
            if (platform is WindowsAudioPlatform windows)
            {
                try
                {
                    string? codec = null;
                    if (observeCodec)
                    {
                        Status.Text = Text("Tools.Report.ObservePlayback");
                        codec = await OutputDiagnostics.ObserveBluetoothCodecAsync(current.Id, token);
                    }
                    var details = await windows.GetDiagnosticsAsync(current.Id, token);
                    lines.AppendLine(details);
                    if (!string.IsNullOrWhiteSpace(codec) && !details.Contains(codec, StringComparison.Ordinal))
                        lines.AppendLine(codec);
                }
                catch (Exception error) when (!token.IsCancellationRequested) { lines.AppendLine(error.Message); }
            }
#endif
            token.ThrowIfCancellationRequested();
            ShowCheck(check, lines);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            canProbe = false;
            ShowCheck(default, new StringBuilder().AppendLine(error.Message));
            Status.Text = Text("Check.ActionFailed");
        }
        finally { activeRead = null; }
    }

    private void ShowCheck(OutputCheck check, StringBuilder local)
    {
        OutputState.Text = check.OutputText;
        EffectState.Text = check.EffectText;
        SignalState.Text = check.SignalText;
        NextStep.Text = Text(check switch
        {
            { Connected: false } => "Tools.Report.Disconnected",
            { Connected: null } => "Check.Retry",
            { Connection: EffectConnection.Invalid or EffectConnection.Disconnected or EffectConnection.Unknown } => "Check.SeeLocal",
            { Signal: OutputSignal.Unavailable } => "Check.Retry",
            { Connection: EffectConnection.Disabled } => "Check.Enable",
            { Signal: OutputSignal.Detected } => "Check.Compare",
            _ => "Check.Play"
        });
        SupportPreview.Text = check.SupportReport();
        ReportText.Text = local.AppendLine($"{Text("Check.Signal")} · {check.SignalText}")
            .Append(Text("Check.Unverified")).ToString()
            .Replace(output!.Id, Text("Tools.Report.RedactedId"), StringComparison.Ordinal);
        Status.Text = Text("Tools.Report.Updated", DateTimeOffset.Now);
    }

    private static async Task<OutputSignal> ReadSignalAsync(string id, CancellationToken token)
    {
#if WINDOWS
        using var monitor = new EndpointSpectrum(id);
        var bins = new float[EndpointSpectrum.BinCount];
#else
        using var monitor = new LinuxSpectrum(id);
#endif
        var result = OutputSignal.Unavailable;
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(2))
        {
            await Task.Delay(100, token).ConfigureAwait(false);
#if WINDOWS
            var state = monitor.Read(bins, out _);
            if (state == EndpointSpectrumState.Unavailable) return OutputSignal.Unavailable;
            if (state == EndpointSpectrumState.Available) return OutputSignal.Detected;
            if (state == EndpointSpectrumState.Silence) result = OutputSignal.NotDetected;
#else
            if (monitor.SignalPresent is bool detected)
            {
                if (detected) return OutputSignal.Detected;
                result = OutputSignal.NotDetected;
            }
#endif
        }
        return result;
    }
}
