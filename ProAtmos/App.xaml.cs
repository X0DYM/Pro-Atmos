using System.IO;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Reflection;
using ProAtmos.Audio;
using ProAtmos.Diagnostics;
using ProAtmos.Direct;
using ProAtmos.Verification;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos;

public partial class App : Application
{
    private ForegroundInstance? foreground;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SetFromUserSettings();

        try
        {
            switch (e.Args)
            {
                case []:
                    if (OpenStudio())
                    {
                        Shutdown(0);
                        return;
                    }
                    StartDesktop();
                    return;
                case ["--legacy-ui"]:
                    StartDesktop();
                    return;
                case ["--background"]:
                    RunAudioMonitor();
                    return;
                case ["--stop-background"]:
                    Shutdown(BackgroundAudioMonitor.StopAndWait());
                    return;
                case ["--setup-output", _]:
                case ["--cleanup-setup"]:
                    Shutdown(Task.Run(() => EqualizerApoSetup.RunInstallerCommandAsync(e.Args))
                        .GetAwaiter().GetResult());
                    return;
                case ["--disable-direct-effect"]:
                    Shutdown(DirectWindowsEffect.RemoveOwnedUserProfiles() ? 0 : 16);
                    return;
                case ["--refresh-direct-effect"]:
                    if (!DirectWindowsEffect.UpgradeConfigured())
                    {
                        Shutdown(2);
                        return;
                    }
                    break;
                case ["--render", var input, var output]:
                    OfflineRender.Run(input, output);
                    break;
                case ["--diagnostics", ..] when e.Args.Length <= 2:
                    var report = new StringBuilder();
                    report.AppendLine($"Pro-Atmos {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}");
                    report.AppendLine(Text("Studio.WindowsOutputs"));
                    foreach (var endpoint in PlaybackDevices.GetOutputs())
                        report.AppendLine().AppendLine(OutputDiagnostics.GetReportAsync(endpoint.Id).GetAwaiter().GetResult());
                    if (e.Args.Length == 2)
                        File.WriteAllText(e.Args[1], report.ToString(), Encoding.UTF8);
                    else
                        Console.WriteLine(report);
                    break;
                default:
                    throw new ArgumentException(Text("Studio.CliWindowsUsage"));
            }
            Shutdown(0);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            if (e.Args.Length == 0)
                MessageBox.Show(exception.Message, "Pro-Atmos", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static bool OpenStudio()
    {
        string launcher = Path.Combine(AppContext.BaseDirectory, "ProAtmos.Desktop.exe");
        if (!File.Exists(launcher))
            return false;
        using var process = Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = false });
        return process is not null;
    }

    private void StartDesktop()
    {
        bool activateWhenShown = false;
        foreground = ForegroundInstance.AcquireOrActivate(Dispatcher, () =>
        {
            if (MainWindow is { IsVisible: true } current)
                ForegroundInstance.Activate(current);
            else
                activateWhenShown = true;
        });
        if (foreground is null)
        {
            Shutdown(0);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Closed += (_, _) => Shutdown();
        window.Show();
        if (activateWhenShown)
            ForegroundInstance.Activate(window);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreground?.Dispose();
        base.OnExit(e);
    }

    private async void RunAudioMonitor()
    {
        try
        {
            await Task.Run(BackgroundAudioMonitor.Run);
            Shutdown(0);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            Shutdown(1);
        }
    }
}
