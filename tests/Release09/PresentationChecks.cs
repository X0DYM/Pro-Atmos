using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ProAtmos.Desktop;
using ProAtmos.Localization;

internal static class PresentationChecks
{
    internal static void Run(string[] args)
    {
        string originalLanguage = UiLanguage.Language;
        var directory = Directory.CreateTempSubdirectory("proatmos-presentation-");
        try
        {
            string path = Path.Combine(directory.FullName, "user-interface.json");
            string audioPath = Path.Combine(directory.FullName, "preferences.json");
            const string earlierProfile = """{"Output":"usb-dac","DraftOutputs":["usb-dac"]}""";
            File.WriteAllText(audioPath, earlierProfile);
            Require(PresentationPreferences.Load(path) is null, "Old audio preferences must not mark onboarding complete.");
            var defaults = new PresentationPreferences("ru-RU", StudioLayout.Classic);
            PresentationPreferences? accepted = null;
            var canceled = new PresentationDialog(defaults, result => accepted = result, result => result.Save(path));
            canceled.Show();
            SelectLanguage(canceled, "en-US");
            Require(Get<TextBlock>(canceled, "Heading").Text == "Choose a language", "First step changes language in place.");
            Invoke(canceled, "CancelButton");
            Require(!File.Exists(path) && accepted is null && UiLanguage.Language == "ru-RU",
                "Cancel restores the original locale and leaves onboarding pending.");

            bool failSave = true;
            var welcome = new PresentationDialog(defaults, result => accepted = result, result =>
            {
                if (failSave)
                    throw new IOException("Test save failure");
                result.Save(path);
            });
            welcome.Show();
            SelectLanguage(welcome, "zh-Hans");
            Invoke(welcome, "ConfirmButton");
            var layout = Get<StackPanel>(welcome, "LayoutSection");
            Require(layout.IsVisible && !Get<StackPanel>(welcome, "LanguageSection").IsVisible && accepted is null
                && !File.Exists(path), "The layout step opens before any settings are written.");
            var modern = Get<RadioButton>(welcome, "NewChoice");
            Require(modern.Focus(), "The layout cards accept keyboard focus.");
            welcome.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            welcome.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Dispatcher.UIThread.RunJobs();
            Require(modern.IsChecked == true, "Keyboard selects the highlighted layout.");
            if (args is [var screenshots])
            {
                using var bitmap = welcome.CaptureRenderedFrame() ?? throw new InvalidOperationException("No welcome frame rendered.");
                Directory.CreateDirectory(screenshots);
                bitmap.Save(Path.Combine(screenshots, "welcome-layout-zh-Hans.png"), new PngBitmapEncoderOptions());
            }
            Invoke(welcome, "ConfirmButton");
            Require(Get<TextBlock>(welcome, "SaveError").IsVisible && !File.Exists(path) && accepted is null,
                "A failed write leaves the same window and choice ready to retry.");
            failSave = false;
            Invoke(welcome, "ConfirmButton");
            var selection = new PresentationPreferences("zh-Hans", StudioLayout.New);
            Require(accepted == selection && PresentationPreferences.Load(path) == selection,
                "The confirmed language and layout survive reload.");
            Require(File.ReadAllText(audioPath) == earlierProfile, "Appearance persistence must preserve the audio preferences.");

            File.WriteAllText(path, """{"Language":"zh-Hans"}""");
            Require(PresentationPreferences.Load(path) is null, "Interrupted or incomplete presentation settings require confirmation.");
            File.WriteAllText(path, """{"Language":"zh-Hans","Layout":"unknown"}""");
            Require(PresentationPreferences.Load(path) is null, "Unsupported layouts require confirmation.");
            selection.Save(path);
            Require(Directory.GetFiles(directory.FullName, "*.tmp").Length == 0
                && PresentationPreferences.Load(path) == selection, "Retry atomically replaces invalid presentation settings.");
        }
        finally
        {
            UiLanguage.Set(originalLanguage);
            directory.Delete(recursive: true);
        }
        Console.WriteLine("PASS first-launch steps, locale preview and cancellation, failure retry, persistent presentation and untouched audio settings.");
    }

    private static void SelectLanguage(Window window, string code)
    {
        Get<ComboBox>(window, "LanguageBox").SelectedItem = UiLanguage.Options.Single(option => option.Code == code);
        Dispatcher.UIThread.RunJobs();
    }

    private static T Get<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing presentation control {name}.");

    private static void Invoke(Window window, string name)
    {
        Get<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
