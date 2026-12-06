using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace ProAtmos.Desktop;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            void OpenStudio(PresentationPreferences preferences, bool show)
            {
                var window = new StudioWindow();
                window.ApplyPresentation(preferences);
                desktop.MainWindow = window;
                Program.OnWindowCreated(window);
                if (show)
                    window.Show();
            }

            if (Program.StartupPresentation is { } saved)
                OpenStudio(saved, show: false);
            else
            {
                var starter = new PresentationDialog(new(Program.StartupLanguage, StudioLayout.Classic),
                    preferences => OpenStudio(preferences, show: true));
                desktop.MainWindow = starter;
                Program.OnWelcomeCreated(starter);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
