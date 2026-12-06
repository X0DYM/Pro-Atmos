using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ProAtmos.Localization;

namespace ProAtmos.Desktop;

internal static class Program
{
    private static StudioWindow? window;
    private static Window? welcome;
    private static string[]? pending;
    internal static PresentationPreferences? StartupPresentation { get; private set; }
    internal static string StartupLanguage { get; private set; } = "en-US";

    [STAThread]
    internal static int Main(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine(typeof(Program).Assembly.GetName().Version!.ToString(3));
            return 0;
        }
        StartupPresentation = PresentationPreferences.Load();
        StartupLanguage = (StartupPresentation ?? PresentationPreferences.SystemDefault()).Language;
        UiLanguage.Set(StartupLanguage);
        if (args is ["--render", var input, var output])
        {
            try { ProAtmos.Verification.OfflineRender.Run(input, output); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
        }
        if (args.Length != 0 && !(args is ["--output-guid", var text] && Guid.TryParse(text, out _)))
        {
            Console.Error.WriteLine(UiLanguage.Text("Presentation.Arguments"));
            return 2;
        }
        pending = args;
        using var session = StudioInstance.Acquire(args, forwarded =>
            Dispatcher.UIThread.Post(() =>
            {
                if (window is not null)
                    window.ActivateFrom(forwarded);
                else
                {
                    if (forwarded.Length != 0)
                        pending = forwarded;
                    if (welcome?.WindowState == WindowState.Minimized)
                        welcome.WindowState = WindowState.Normal;
                    welcome?.Activate();
                }
            }));
        return session is null ? 0 : DesktopFonts.Configure(AppBuilder.Configure<App>().UsePlatformDetect())
            .StartWithClassicDesktopLifetime(args);
    }

    internal static void OnWelcomeCreated(Window starter) => welcome = starter;

    internal static void OnWindowCreated(StudioWindow studio)
    {
        welcome = null;
        window = studio;
        studio.ActivateFrom(pending ?? []);
        pending = null;
    }
}
