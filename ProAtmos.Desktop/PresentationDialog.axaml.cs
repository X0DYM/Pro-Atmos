using Avalonia.Controls;
using Avalonia.Controls.Templates;
using ProAtmos.Localization;

namespace ProAtmos.Desktop;

internal sealed partial class PresentationDialog : Window
{
    private readonly string originalLanguage;
    private readonly bool firstRun;
    private readonly Action<PresentationPreferences> save;
    private readonly Action<PresentationPreferences>? openStudio;
    private bool layoutStep;
    private bool confirmed;

    public PresentationDialog() : this(PresentationPreferences.SystemDefault()) { }

    internal PresentationDialog(PresentationPreferences current, Action<PresentationPreferences>? openStudio = null,
        Action<PresentationPreferences>? save = null)
    {
        this.openStudio = openStudio;
        this.save = save ?? (settings => settings.Save());
        firstRun = openStudio is not null;
        originalLanguage = current.Language;
        InitializeComponent();
        LanguageBox.ItemsSource = UiLanguage.Options.OrderBy(option => option.Code != "ru-RU").ToArray();
        LanguageBox.ItemTemplate = new FuncDataTemplate<UiLanguage.Option>(
            (option, _) => new TextBlock { Text = option?.Name });
        LanguageBox.SelectedItem = UiLanguage.Options.First(language => language.Code == current.Language);
        ClassicChoice.IsChecked = current.Layout == StudioLayout.Classic;
        NewChoice.IsChecked = current.Layout == StudioLayout.New;
        ShowInTaskbar = firstRun;
        if (firstRun)
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        LanguageBox.SelectionChanged += (_, _) =>
        {
            if (LanguageBox.SelectedItem is UiLanguage.Option language)
                UiLanguage.Set(language.Code);
        };
        BackButton.Click += (_, _) => SetStep(false);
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
        Title = firstRun ? "Pro-Atmos" : UiLanguage.Text("Presentation.Title");
        Heading.Text = firstRun
            ? UiLanguage.Text(layoutStep ? "Presentation.ChooseLayout" : "Presentation.ChooseLanguage")
            : Title;
        Intro.Text = UiLanguage.Text(firstRun && !layoutStep ? "Presentation.LanguageIntro" : "Presentation.LayoutIntro");
        LanguageSection.IsVisible = !firstRun || !layoutStep;
        LayoutSection.IsVisible = !firstRun || layoutStep;
        LayoutHeading.IsVisible = !firstRun;
        BackButton.IsVisible = firstRun && layoutStep;
        ConfirmButton.Content = UiLanguage.Text(!firstRun ? "Presentation.Save" :
            layoutStep ? "Presentation.Start" : "Presentation.Next");
        if (SaveError.IsVisible)
            SaveError.Text = UiLanguage.Text("Presentation.SaveError");
    }

    private void SetStep(bool selectLayout)
    {
        layoutStep = selectLayout;
        SaveError.IsVisible = false;
        Paint();
        if (selectLayout)
            (NewChoice.IsChecked == true ? NewChoice : ClassicChoice).Focus();
        else
            LanguageBox.Focus();
    }

    private void Confirm()
    {
        if (firstRun && !layoutStep)
        {
            SetStep(true);
            return;
        }
        if (LanguageBox.SelectedItem is not UiLanguage.Option language)
            return;
        var settings = new PresentationPreferences(language.Code, NewChoice.IsChecked == true ? StudioLayout.New : StudioLayout.Classic);
        try { save(settings); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SaveError.Text = UiLanguage.Text("Presentation.SaveError");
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
