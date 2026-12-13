using Avalonia;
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
            var defaults = new PresentationPreferences("ru-RU");
            UiLanguage.Set(defaults.Language);
            PresentationPreferences? accepted = null;
            var canceled = new PresentationDialog(defaults, result => accepted = result, result => result.Save(path));
            canceled.Show();
            SelectLanguage(canceled, "en-US");
            Require(Get<TextBlock>(canceled, "Heading").Text == "Choose a language", "Language changes in place.");
            Invoke(canceled, "CancelButton");
            Require(!File.Exists(path) && accepted is null && UiLanguage.Language == defaults.Language,
                "Cancel restores the original locale and leaves onboarding pending.");

            bool failSave = true;
            var welcome = new PresentationDialog(defaults, result =>
            {
                Require(accepted is null && PresentationPreferences.Load(path) == result,
                    "The first confirmation opens the studio exactly once after persistence.");
                accepted = result;
            }, result =>
            {
                if (failSave)
                    throw new IOException("Test save failure");
                result.Save(path);
            });
            welcome.Show();
            foreach (var language in UiLanguage.Options)
            {
                SelectLanguage(welcome, language.Code);
                welcome.UpdateLayout();
                var confirm = Get<Button>(welcome, "ConfirmButton");
                Require(UiLanguage.Language == language.Code &&
                    Get<TextBlock>(welcome, "Heading").Text == UiLanguage.Text("Presentation.ChooseLanguage") &&
                    Equals(confirm.Content, UiLanguage.Text("Presentation.Start")),
                    $"The first page offers a direct path to the studio in {language.Code}.");
                foreach (var control in new Control[] { Get<ComboBox>(welcome, "LanguageBox"),
                    Get<Button>(welcome, "CancelButton"), confirm })
                {
                    var position = control.TranslatePoint(default, welcome);
                    Require(position is { } p && p.X >= 0 && p.Y >= 0 && p.X + control.Bounds.Width <= welcome.Bounds.Width &&
                        p.Y + control.Bounds.Height <= welcome.Bounds.Height && control.Focus(),
                        $"The welcome controls fit and are keyboard-accessible in {language.Code}.");
                }
                if (args is [var screenshots])
                {
                    using var bitmap = welcome.CaptureRenderedFrame() ?? throw new InvalidOperationException("No welcome frame rendered.");
                    Directory.CreateDirectory(screenshots);
                    bitmap.Save(Path.Combine(screenshots, $"welcome-{language.Code}.png"), new PngBitmapEncoderOptions());
                }
            }

            SelectLanguage(welcome, "zh-Hans");
            Get<Button>(welcome, "ConfirmButton").Focus();
            welcome.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
            welcome.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
            Dispatcher.UIThread.RunJobs();
            Require(Get<TextBlock>(welcome, "SaveError").IsVisible && !File.Exists(path) && accepted is null &&
                Get<TextBlock>(welcome, "SaveError").Text == UiLanguage.Text("Presentation.SaveError"),
                "A failed first confirmation leaves the same window and choice ready to retry.");
            failSave = false;
            Invoke(welcome, "ConfirmButton");
            var selection = new PresentationPreferences("zh-Hans");
            Require(accepted == selection && PresentationPreferences.Load(path) == selection && !welcome.IsVisible,
                "A single successful confirmation opens the studio in the chosen language.");

            foreach (string layout in new[] { "Classic", "New" })
            {
                string legacy = $$"""{"Language":"zh-Hans","Layout":"{{layout}}"}""";
                File.WriteAllText(path, legacy);
                Require(PresentationPreferences.Load(path) == selection && File.ReadAllText(path) == legacy,
                    $"Upgrade retains the language of the {layout} layout without rewriting the old file.");
            }

            var owner = new Window();
            owner.Show();
            try
            {
                var settings = new PresentationDialog(selection, save: result => result.Save(path));
                var closing = settings.ShowDialog<PresentationPreferences?>(owner);
                SelectLanguage(settings, "ru-RU");
                Invoke(settings, "ConfirmButton");
                Require(closing.IsCompletedSuccessfully && closing.Result == defaults &&
                    PresentationPreferences.Load(path) == defaults && !File.ReadAllText(path).Contains("Layout"),
                    "Saving from Settings replaces a legacy layout with the chosen language only.");
            }
            finally { owner.Close(); }

            foreach (string invalid in new[] { "", "{", "{}", """{"Language":null}""", """{"Language":"unknown"}""",
                """{"Language":"en-US","Language":"ru-RU"}""", new string(' ', 4097) + """{"Language":"en-US"}""" })
            {
                File.WriteAllText(path, invalid);
                Require(PresentationPreferences.Load(path) is null, "Invalid or incomplete settings require confirmation.");
            }
            selection.Save(path);
            Require(Directory.GetFiles(directory.FullName, "*.tmp").Length == 0
                && PresentationPreferences.Load(path) == selection, "Retry atomically replaces invalid presentation settings.");
            Require(File.ReadAllText(audioPath) == earlierProfile, "Changing the language preserves the audio preferences.");
        }
        finally
        {
            UiLanguage.Set(originalLanguage);
            directory.Delete(recursive: true);
        }
        Console.WriteLine("PASS single-step language selection, keyboard, cancellation, retry, Classic/New migration and untouched audio settings.");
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
