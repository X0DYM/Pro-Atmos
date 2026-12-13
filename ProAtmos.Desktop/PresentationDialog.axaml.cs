using Avalonia.Controls;
using Avalonia.Controls.Templates;
using ProAtmos.Localization;

namespace ProAtmos.Desktop;

internal sealed partial class PresentationDialog : Window
{
    private readonly string originalLanguage;
    private readonly Action<PresentationPreferences> save;
    private readonly Action<PresentationPreferences>? openStudio;
    private bool confirmed;

    public PresentationDialog() : this(PresentationPreferences.SystemDefault()) { }

    internal PresentationDialog(PresentationPreferences current, Action<PresentationPreferences>? openStudio = null,
        Action<PresentationPreferences>? save = null)
    {
        this.openStudio = openStudio;
        this.save = save ?? (settings => settings.Save());
        originalLanguage = current.Language;
        InitializeComponent();
        LanguageBox.ItemsSource = UiLanguage.Options;
        LanguageBox.ItemTemplate = new FuncDataTemplate<UiLanguage.Option>(
            (option, _) => new TextBlock { Text = option?.Name });
        LanguageBox.SelectedItem = UiLanguage.Options.First(language => language.Code == current.Language);
        if (openStudio is not null)
        {
            ShowInTaskbar = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        LanguageBox.SelectionChanged += (_, _) =>
        {
            if (LanguageBox.SelectedItem is UiLanguage.Option language)
                UiLanguage.Set(language.Code);
        };
        CancelButton.Click += (_, _) => Close();
        ConfirmButton.Click += (_, _) => Confirm();
        Opened += (_, _) => LanguageBox.Focus();
        Closed += (_, _) =>
        {
            UiLanguage.Changed -= Paint;
            if (!confirmed)
                UiLanguage.Set(originalLanguage);
        };
        UiLanguage.Changed += Paint;
        Paint();
    }

    private void Paint()
    {
        bool firstRun = openStudio is not null;
        Title = firstRun ? "Pro-Atmos" : UiLanguage.Text("Presentation.Title");
        Heading.Text = UiLanguage.Text(firstRun ? "Presentation.ChooseLanguage" : "Presentation.Title");
        Intro.Text = UiLanguage.Text(firstRun ? "Presentation.StartIntro" : "Presentation.SettingsIntro");
        ConfirmButton.Content = UiLanguage.Text(firstRun ? "Presentation.Start" : "Presentation.Save");
    }

    private void Confirm()
    {
        if (LanguageBox.SelectedItem is not UiLanguage.Option language)
            return;
        var settings = new PresentationPreferences(language.Code);
        try { save(settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SaveError.IsVisible = true;
            return;
        }
        confirmed = true;
        if (openStudio is null)
            Close(settings);
        else
        {
            openStudio(settings);
            Close();
        }
    }
}
