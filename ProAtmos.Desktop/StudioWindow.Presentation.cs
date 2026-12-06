using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ProAtmos.Localization;

namespace ProAtmos.Desktop;

internal sealed partial class StudioWindow
{
    private PresentationPreferences? presentation;
    internal StudioLayout CurrentLayout { get; private set; }

    internal void ApplyPresentation(PresentationPreferences settings)
    {
        if (presentation is null)
        {
            UiLanguage.Changed += OnPresentationLanguageChanged;
            Closed += (_, _) => UiLanguage.Changed -= OnPresentationLanguageChanged;
        }
        presentation = settings;
        UiLanguage.Set(settings.Language);
        bool wasRendering = rendering;
        rendering = true;
        try { ApplyLayout(settings.Layout); }
        finally { rendering = wasRendering; }
    }

    private void OnPresentationLanguageChanged() => RefreshPresentationText();

    private async void ShowPresentationSettings(object? sender, RoutedEventArgs args)
    {
        var current = presentation ?? new PresentationPreferences(UiLanguage.Language, CurrentLayout);
        var dialog = new PresentationDialog(current);
        var chosen = await dialog.ShowDialog<PresentationPreferences?>(this);
        if (chosen is not null)
            ApplyPresentation(chosen);
        MenuButton.Focus();
    }

    private void ApplyLayout(StudioLayout layout)
    {
        if (CurrentLayout == layout)
            return;
        bool wide = layout == StudioLayout.New;
        CurrentLayout = layout;

        StudioTitle.IsVisible = !wide;
        HeaderGrid.ColumnDefinitions = new(wide ? "Auto,*,Auto" : "Auto,*,Auto,Auto");
        Grid.SetColumn(MenuButton, wide ? 0 : 3);
        MenuButton.Margin = wide ? new Thickness(0, 0, 4, 0) : default;
        Workspace.ColumnDefinitions = new(wide ? "*,0" : "*,245");
        EqualizerSurface.Margin = wide ? new(20, 10, 20, 9) : new(20, 16, 16, 14);
        EqualizerFooter.Margin = wide ? new(0, 5, 0, 0) : new(0, 10, 0, 0);
        Inspector.IsVisible = !wide;
        NewProfileSlot.IsVisible = NewEditorSlot.IsVisible = wide;

        if (wide)
        {
            InspectorSections.Children.Remove(ProfileEditor);
            InspectorSections.Children.Remove(BandEditor);
            InspectorSections.Children.Remove(RoomEditor);
            EqualizerFooter.Children.Remove(OutputGainEditor);
            NewProfileSlot.Children.Add(ProfileEditor);
            NewEditorSlot.Children.Add(BandEditor);
            NewEditorSlot.Children.Add(RoomEditor);
            RoomEditor.Children.Add(OutputGainEditor);
        }
        else
        {
            NewProfileSlot.Children.Remove(ProfileEditor);
            NewEditorSlot.Children.Remove(BandEditor);
            NewEditorSlot.Children.Remove(RoomEditor);
            RoomEditor.Children.Remove(OutputGainEditor);
            InspectorSections.Children.Insert(0, BandEditor);
            InspectorSections.Children.Insert(2, RoomEditor);
            InspectorSections.Children.Add(ProfileEditor);
            EqualizerFooter.Children.Add(OutputGainEditor);
        }

        DestinationCaption.IsVisible = !wide;
        ProfileEditor.ColumnDefinitions = new(wide ? "*,165,Auto" : "*");
        ProfileEditor.RowDefinitions = new(wide ? "Auto" : "Auto,Auto,Auto");
        Place(ProfileButton, wide ? 0 : 1);
        Place(DestinationField, 0, wide ? 1 : 0);
        Place(CompareButton, wide ? 0 : 2, wide ? 2 : 0);

        BandEditor.ColumnDefinitions = new(wide ? "2.1*,1.6*,*,*,1.55*" : "*,*");
        BandEditor.RowDefinitions = new(wide ? "Auto,Auto" : "Auto,Auto,Auto,Auto,Auto");
        BandEditor.RowSpacing = wide ? 3 : 7;
        FilterCaption.IsVisible = wide;
        BandTitle.Classes.Set("section", !wide);
        BandTitle.Classes.Set("label", wide);
        Place(BandPicker, 1, columns: wide ? 1 : 2);
        Place(FilterField, wide ? 0 : 2, wide ? 1 : 0, wide ? 1 : 2, wide ? 2 : 1);
        Place(FrequencyField, wide ? 0 : 3, wide ? 2 : 0, rows: wide ? 2 : 1);
        Place(BandGainField, wide ? 0 : 3, wide ? 3 : 1, rows: wide ? 2 : 1);
        Place(QualityField, wide ? 0 : 4, wide ? 4 : 0, wide ? 1 : 2, wide ? 2 : 1);

        RoomEditor.ColumnDefinitions = new(wide ? "Auto,214,*,1.2*" : "*");
        RoomEditor.RowDefinitions = new(wide ? "Auto" : "Auto,Auto,Auto");
        RoomTitle.Classes.Set("section", !wide);
        Place(RoomBox, wide ? 0 : 1, wide ? 1 : 0);
        Place(DepthControls, wide ? 0 : 2, wide ? 2 : 0);
        OutputGainEditor.ColumnDefinitions = new(wide ? "*,Auto" : "Auto,*,Auto");
        OutputGainEditor.RowDefinitions = new(wide ? "Auto,Auto" : "Auto");
        OutputGainEditor.Margin = wide ? default : new(0, 12, 0, 0);
        OutputGainLabel.Classes.Set("label", wide);
        OutputGainLabel.Margin = wide ? default : new(0, 0, 12, 0);
        Place(OutputGainEditor, wide ? 0 : 1, wide ? 3 : 0, wide ? 1 : 2);
        Place(OutputGainLabel, 0, columns: wide ? 2 : 1);
        Place(OutputGain, wide ? 1 : 0, wide ? 0 : 1);
        Place(OutputGainEntry, wide ? 1 : 0, wide ? 1 : 2);
    }

    private static void Place(Control control, int row, int column = 0, int columns = 1, int rows = 1)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, columns);
        Grid.SetRowSpan(control, rows);
    }
}
