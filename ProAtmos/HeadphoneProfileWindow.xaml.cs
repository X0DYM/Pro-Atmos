using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;
using ProAtmos.Direct;

namespace ProAtmos;

public partial class HeadphoneProfileWindow : Window
{
    private sealed record Choice<T>(T Value, string Title);

    private sealed record SearchResult(CatalogProduct Product, string Description)
    {
        public string DisplayName => Product.DisplayName;
        public string AccessibleName => $"{DisplayName}. {Description}";
    }

    private sealed record PresetChoice(HeadphoneCorrection Correction, string Author, string? SourceUrl, string Title);

    private static readonly Choice<int?>[] Positions =
    [
        new(null, "Не указано"), new(1, "1 · Light Bass"), new(2, "2 · Linear"),
        new(3, "3 · Vibrant Bass"), new(4, "4 · Heavy Bass")
    ];

    private readonly HeadphoneProfile? current;
    private readonly int sampleRate;
    private readonly bool processingActive;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private HeadphoneCatalog? catalog;
    private CatalogProduct? product;
    private HeadphoneCorrection? retained;
    private HeadphoneCorrection? remembered;
    private HeadphoneCorrection? candidate;
    private bool ready;
    private bool updating;
    private bool manual;
    private bool closed;

    public HeadphoneProfile? Result { get; private set; }

    internal HeadphoneProfileWindow(string endpointName, HeadphoneProfile? current, int? sampleRate = null,
        bool processingActive = true)
    {
        InitializeComponent();
        this.current = current;
        this.sampleRate = sampleRate is > 1000 ? sampleRate.Value : 48000;
        this.processingActive = processingActive;
        DeviceLabel.Text = endpointName;
        RemoveButton.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        DriverBox.ItemsSource = new Choice<HeadphoneDriverType>[]
        {
            new(HeadphoneDriverType.Unknown, "Не указано"), new(HeadphoneDriverType.Dynamic, "Динамический"),
            new(HeadphoneDriverType.PlanarMagnetic, "Планарный"), new(HeadphoneDriverType.BalancedArmature, "Арматурный"),
            new(HeadphoneDriverType.Electrostatic, "Электростатический"), new(HeadphoneDriverType.Hybrid, "Гибридный"),
            new(HeadphoneDriverType.Other, "Другой")
        };
        PadsBox.ItemsSource = new Choice<HeadphonePads>[]
        {
            new(HeadphonePads.Unknown, "Не указано"), new(HeadphonePads.Stock, "Штатные"),
            new(HeadphonePads.Replacement, "Сменные")
        };
        LeftSliderBox.ItemsSource = Positions;
        RightSliderBox.ItemsSource = Positions;
        BrandBox.ItemsSource = new Choice<string?>[] { new(null, "Все производители") };
        BrandBox.SelectedIndex = 0;
        ModelBox.Text = current?.Model ?? "";
        LoadPhysicalSettings(current);
        LoadTechnicalDetails(current);
        searchDelay.Tick += (_, _) => RunSearch();
        ContentRendered += LoadCatalog;
        Closed += (_, _) =>
        {
            closed = true;
            searchDelay.Stop();
            lifetime.Cancel();
            lifetime.Dispose();
        };
        ready = true;
        UpdateDetails();
    }

    private string? CurrentProductId => current?.CatalogProductId ??
        (current?.Model == HeadphonePresets.DemoModel ? HeadphonePresets.DemoProductId : null);

    private string? SelectedProductId => product?.Id ??
        (!manual || string.Equals(ModelName, current?.Model, StringComparison.Ordinal) ? current?.CatalogProductId : null);

    private string ModelName => ModelBox.Text.Trim().Equals(HeadphonePresets.DemoModel, StringComparison.OrdinalIgnoreCase)
        ? HeadphonePresets.DemoModel : ModelBox.Text.Trim();

    private bool RequiresPhysicalSettings => ModelName == HeadphonePresets.DemoModel ||
        (SelectedProductId is { } id && HeadphonePresets.RequiresPhysicalSettings(id));

    private bool SameModel => current is not null &&
        (product is { } selected ? selected.Id == CurrentProductId :
            string.Equals(ModelName, current.Model, StringComparison.Ordinal));

    private bool SameVariant => SameModel && (!RequiresPhysicalSettings ||
        (GetChoice<HeadphonePads>(PadsBox) == current!.Pads &&
         GetChoice<int?>(LeftSliderBox) == current.LeftSlider && GetChoice<int?>(RightSliderBox) == current.RightSlider));

    private async void LoadCatalog(object? sender, EventArgs args)
    {
        ContentRendered -= LoadCatalog;
        Width = Math.Min(Width, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 20));
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 20));
        SearchBox.Focus();
        RefreshButton.IsEnabled = false;
        Announce(CatalogStatus, "Загружаем встроенный каталог…");
        try
        {
            var loaded = await HeadphonePresets.LoadCatalogAsync(lifetime.Token);
            if (!closed)
                InstallCatalog(loaded);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) when (IsCatalogError(ex))
        {
            Announce(CatalogStatus, "Каталог недоступен. Можно ввести модель вручную.");
        }
        finally
        {
            if (!closed)
                RefreshButton.IsEnabled = true;
        }
    }

    private async void RefreshCatalog(object sender, RoutedEventArgs args)
    {
        RefreshButton.IsEnabled = false;
        Announce(CatalogStatus, "Проверяем обновление OPRA…");
        try
        {
            var loaded = await HeadphonePresets.RefreshCatalogAsync(lifetime.Token);
            if (!closed)
                InstallCatalog(loaded);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) when (ex is OperationCanceledException || IsCatalogError(ex))
        {
            Announce(CatalogStatus, catalog is null ? "Каталог недоступен. Можно ввести модель вручную."
                : "Обновление не удалось. Доступна прежняя версия каталога.");
        }
        finally
        {
            if (!closed)
                RefreshButton.IsEnabled = true;
        }
    }

    private static bool IsCatalogError(Exception ex) =>
        ex is InvalidDataException or IOException or HttpRequestException or UnauthorizedAccessException;

    private void InstallCatalog(HeadphoneCatalog loaded)
    {
        catalog = loaded;
        string? brand = GetChoice<string?>(BrandBox);
        var oldSelection = PresetBox.SelectedItem as PresetChoice;
        updating = true;
        try
        {
            BrandBox.ItemsSource = new[] { new Choice<string?>(null, "Все производители") }
                .Concat(catalog.Brands.Select(name => new Choice<string?>(name, name))).ToArray();
            Select(BrandBox, brand is not null && catalog.Brands.Contains(brand) ? brand : null);
            if (!manual)
            {
                string? oldId = product?.Id;
                product = catalog.FindProduct(product?.Id ?? CurrentProductId);
                if (product is null && oldId is not null)
                    manual = true;
            }
        }
        finally { updating = false; }

        string revision = catalog.Revision;
        CatalogRevisionText.Text = $"Снимок {revision[..Math.Min(10, revision.Length)]} · {catalog.PresetCount:N0} пресетов";
        CatalogRevisionText.ToolTip = $"Ревизия OPRA {revision}";
        RunSearch();
        UpdateDetails(oldSelection?.Correction);
    }

    private void SearchTextChanged(object sender, TextChangedEventArgs args)
    {
        if (!ready || catalog is null)
            return;
        searchDelay.Stop();
        searchDelay.Start();
    }

    private void SearchFilterChanged(object sender, RoutedEventArgs args)
    {
        if (ready && !updating)
            RunSearch();
    }

    private void RunSearch()
    {
        searchDelay.Stop();
        if (catalog is null)
            return;
        var matches = catalog.Search(SearchBox.Text, GetChoice<string?>(BrandBox), OnlyWithPreset.IsChecked == true);
        var duplicates = matches.GroupBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = matches.Select(item => new SearchResult(item, DescribeResult(item, duplicates.Contains(item.DisplayName)))).ToArray();
        updating = true;
        try
        {
            ResultsList.ItemsSource = rows;
            ResultsList.SelectedItem = rows.FirstOrDefault(row => row.Product.Id == product?.Id);
        }
        finally { updating = false; }
        Announce(CatalogStatus, rows.Length == 0 ? "Совпадений нет. Уточните поиск или введите модель вручную."
            : $"Найдено: {rows.Length:N0}");
    }

    private static string DescribeResult(CatalogProduct item, bool duplicate)
    {
        string description = item.Presets.Count == 0 ? "Пока нет пресета в каталоге" : $"Пресетов: {item.Presets.Count:N0}";
        if (!duplicate)
            return description;
        var distinguishingPreset = item.Presets.FirstOrDefault();
        return distinguishingPreset is null ? $"{description} · {item.Id}" :
            $"{distinguishingPreset.Author} · {distinguishingPreset.Details} · {item.Id}";
    }

    private void ProductChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || updating || ResultsList.SelectedItem is not SearchResult row)
            return;
        bool changed = row.Product.Id != product?.Id;
        product = row.Product;
        manual = false;
        if (changed)
        {
            updating = true;
            try
            {
                ModelBox.Text = product.DisplayName;
                var existing = SameModel ? current : null;
                LoadPhysicalSettings(existing);
                LoadTechnicalDetails(existing);
                PropertiesSection.IsExpanded = false;
            }
            finally { updating = false; }
            DetailsScroll.ScrollToTop();
        }
        SetActionStatus("");
        UpdateDetails(changed ? null : (PresetBox.SelectedItem as PresetChoice)?.Correction);
    }

    private void EnterManual(object sender, RoutedEventArgs args)
    {
        string query = SearchBox.Text.Trim();
        string model = query.Length == 0 ? ModelName : query;
        bool inheritCurrent = current is not null && string.Equals(model, current.Model, StringComparison.OrdinalIgnoreCase);
        updating = true;
        try
        {
            manual = true;
            product = null;
            ResultsList.SelectedItem = null;
            ModelBox.Text = model;
            LoadPhysicalSettings(inheritCurrent ? current : null);
            LoadTechnicalDetails(inheritCurrent ? current : null);
        }
        finally { updating = false; }
        SetActionStatus("");
        PropertiesSection.IsExpanded = true;
        UpdateDetails();
        ModelBox.Focus();
        ModelBox.SelectAll();
    }

    private void LoadPhysicalSettings(HeadphoneProfile? profile)
    {
        Select(PadsBox, profile?.Pads ?? HeadphonePads.Unknown);
        Select(LeftSliderBox, profile?.LeftSlider);
        Select(RightSliderBox, profile?.RightSlider);
    }

    private void LoadTechnicalDetails(HeadphoneProfile? profile)
    {
        bool demo = product?.Id == HeadphonePresets.DemoProductId;
        ImpedanceBox.Text = DisplayNumber(profile is not null ? profile.ImpedanceOhms : product?.ImpedanceOhms ?? (demo ? 16 : null));
        DiameterBox.Text = DisplayNumber(profile is not null ? profile.DriverDiameterMm : product?.DriverDiameterMm);
        Select(DriverBox, profile?.DriverType ?? (demo ? HeadphoneDriverType.Dynamic : product?.DriverType ?? HeadphoneDriverType.Unknown));
    }

    private void ModelChanged(object sender, TextChangedEventArgs args)
    {
        if (ready && !updating)
            UpdateDetails();
    }

    private void PhysicalVariantChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ready && !updating)
            UpdateDetails((PresetBox.SelectedItem as PresetChoice)?.Correction);
    }

    private void PresetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ready && !updating)
            UpdatePreview();
    }

    private void UpdateDetails(HeadphoneCorrection? preferredPreset = null)
    {
        bool editing = product is not null || manual || current is not null;
        ProfileDetails.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        NoModelHint.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        ModelBox.IsReadOnly = product is not null;
        SetLink(ManufacturerText, ManufacturerLink, product?.ManufacturerUrl);
        DemoSettings.Visibility = RequiresPhysicalSettings ? Visibility.Visible : Visibility.Collapsed;
        retained = SameVariant ? current?.Correction : null;
        remembered = SameVariant ? current?.RememberedCorrection : null;
        var presets = AvailablePresets().ToList();
        AddSavedPreset(presets, retained ?? remembered);

        updating = true;
        try
        {
            PresetChooser.Visibility = presets.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            PresetBox.ItemsSource = presets;
            var preferred = preferredPreset ?? retained ?? remembered;
            string? id = preferred?.Id ?? (SameVariant ? current?.SelectedPresetId : null);
            string? matchingVariant = product is { } selected && SearchBox.Text.Length > 0
                ? HeadphoneCatalog.FindUniqueVariant(selected, SearchBox.Text)?.Id : null;
            PresetBox.SelectedItem = presets.FirstOrDefault(item => HasSameFilters(item.Correction, preferred)) ??
                presets.FirstOrDefault(item => item.Correction.Id == id) ??
                presets.FirstOrDefault(item => item.Correction.Id == matchingVariant) ?? presets.FirstOrDefault();
        }
        finally { updating = false; }
        UpdatePreview();
    }

    private IEnumerable<PresetChoice> AvailablePresets()
    {
        int? position = MatchingPosition();
        var selected = product ?? (ModelName == HeadphonePresets.DemoModel
            ? catalog?.FindProduct(HeadphonePresets.DemoProductId) : null);
        if (selected is null)
            return [];
        bool physical = RequiresPhysicalSettings;
        return selected.Presets.Where(preset => !physical || (position is not null && preset.RequiredPosition == position))
            .Select(preset => new PresetChoice(preset.Correction, preset.Author, preset.SourceUrl,
                $"{preset.Author} · {preset.Details}"));
    }

    private int? MatchingPosition()
    {
        int? left = GetChoice<int?>(LeftSliderBox);
        return GetChoice<HeadphonePads>(PadsBox) == HeadphonePads.Stock && left == GetChoice<int?>(RightSliderBox)
            ? left : null;
    }

    private static void AddSavedPreset(List<PresetChoice> choices, HeadphoneCorrection? saved)
    {
        if (saved is null || choices.Any(item => HasSameFilters(item.Correction, saved)))
            return;
        string author = saved.Author ?? "Сохранённый пресет";
        string title = saved.Details is { } details ? $"Сохранённая версия · {author} · {details}" : "Сохранённые фильтры профиля";
        choices.Add(new(saved, author, saved.SourceUrl, title));
    }

    private void UpdatePreview()
    {
        PresetChoice? selected = PresetBox.SelectedItem as PresetChoice;
        candidate = selected?.Correction;
        bool activeCandidate = HasSameFilters(candidate, retained);
        bool canApply = candidate is not null && !activeCandidate;
        CorrectionButton.Visibility = candidate is not null ? Visibility.Visible : Visibility.Collapsed;
        CorrectionButton.Content = canApply ? "Применить пресет" : "Выключить коррекцию";
        CorrectionButton.Tag = canApply ? "Accent" : null;
        SaveButton.IsEnabled = ModelName.Length != 0;
        string hint = current?.Correction is not null && retained is null
            ? "Сохранение другой модели или варианта отключит прежнюю коррекцию."
            : !processingActive && canApply ? "Пресет вступит в силу после включения обработки этого выхода." : "";
        SaveHint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Announce(SaveHint, hint);
        PreviewBorder.Visibility = candidate is not null ? Visibility.Visible : Visibility.Collapsed;
        Announce(PresetLabel, DescribePreset(activeCandidate));
        PresetAuthor.Text = selected?.Author ?? "";
        SetLink(PresetSourceText, PresetSourceLink, selected?.SourceUrl);
        DrawPreview();
    }

    private string DescribePreset(bool active)
    {
        if (candidate is null)
        {
            if (!RequiresPhysicalSettings)
                return "Пока нет пресета в каталоге. Доступна ручная настройка эквалайзера.";
            if (MatchingPosition() is not int position)
                return "Укажите штатные амбушюры и одинаковое положение ползунков обеих чашек.";
            return $"Для положения {position} у выбранного варианта нет пресета. Проверьте карточку модели.";
        }
        string state = active ? "Пресет сохранён для выхода"
            : retained is not null ? "Предпросмотр. Для выхода сохранён другой пресет." : "Предпросмотр";
        return $"{state} · Полос: {candidate.Bands.Length} · Предусиление пресета: {candidate.PreampDb:+0.##;−0.##;0} дБ";
    }

    private static bool HasSameFilters(HeadphoneCorrection? candidate, HeadphoneCorrection? saved) =>
        candidate is not null && saved is not null && candidate.Id == saved.Id &&
        candidate.PreampDb == saved.PreampDb && candidate.Bands.SequenceEqual(saved.Bands);

    private void SaveProfile(object sender, RoutedEventArgs args)
        => ConfirmProfile(retained, retained is null ? remembered ?? candidate : null);

    private void ChangeCorrection(object sender, RoutedEventArgs args)
    {
        if (HasSameFilters(candidate, retained))
            ConfirmProfile(null, retained);
        else if (candidate is not null)
            ConfirmProfile(candidate, null);
    }

    private void ConfirmProfile(HeadphoneCorrection? correction, HeadphoneCorrection? selected)
    {
        try
        {
            var profile = BuildProfile() with
            {
                ImpedanceOhms = ParseNumber(ImpedanceBox.Text, "импеданс в Ом"),
                DriverDiameterMm = ParseNumber(DiameterBox.Text, "диаметр в мм"),
                DriverType = GetChoice<HeadphoneDriverType>(DriverBox),
                Correction = correction?.Copy(),
                SelectedPresetId = (correction ?? selected)?.Id,
                RememberedCorrection = selected?.Copy()
            };
            profile.Validate();
            Result = profile;
            DialogResult = true;
        }
        catch (ArgumentException ex)
        {
            PropertiesSection.IsExpanded = true;
            SetActionStatus(ex.Message);
        }
    }

    private HeadphoneProfile BuildProfile() => new(ModelName, null, null, HeadphoneDriverType.Unknown,
        RequiresPhysicalSettings ? GetChoice<HeadphonePads>(PadsBox) : HeadphonePads.Unknown,
        RequiresPhysicalSettings ? GetChoice<int?>(LeftSliderBox) : null,
        RequiresPhysicalSettings ? GetChoice<int?>(RightSliderBox) : null, null, CatalogProductId: SelectedProductId);

    private void RemoveProfile(object sender, RoutedEventArgs args)
    {
        Result = null;
        DialogResult = true;
    }

    private void WindowKeyboard(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            args.Handled = true;
        }
    }

    private void SearchKeyboard(object sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Down or Key.Enter))
            return;
        if (searchDelay.IsEnabled)
            RunSearch();
        object? first = ResultsList.SelectedItem ?? (ResultsList.Items.Count > 0 ? ResultsList.Items[0] : null);
        if (first is not null)
        {
            ResultsList.SelectedItem = first;
            ResultsList.ScrollIntoView(first);
            ResultsList.UpdateLayout();
            (ResultsList.ItemContainerGenerator.ContainerFromItem(first) as ListBoxItem)?.Focus();
        }
        args.Handled = true;
    }

    private void ResultsKeyboard(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter)
            return;
        if (PresetChooser.IsVisible)
            PresetBox.Focus();
        else if (DemoSettings.IsVisible)
            LeftSliderBox.Focus();
        else if (SaveButton.IsEnabled)
            SaveButton.Focus();
        args.Handled = true;
    }

    private static void SetLink(FrameworkElement text, Hyperlink link, string? address)
    {
        Uri? uri = Uri.TryCreate(address, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps
            ? parsed : null;
        link.NavigateUri = uri;
        text.Visibility = uri is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenSource(object sender, RequestNavigateEventArgs args)
    {
        args.Handled = true;
        if (!args.Uri.IsAbsoluteUri || args.Uri.Scheme != Uri.UriSchemeHttps)
            return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            SetActionStatus("Не удалось открыть ссылку в браузере.");
        }
    }

    private void SetActionStatus(string message)
    {
        ActionStatus.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Announce(ActionStatus, message);
    }

    private static void Announce(TextBlock block, string text)
    {
        if (block.Text == text)
            return;
        block.Text = text;
        FrameworkElementAutomationPeer.FromElement(block)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void PreviewResized(object sender, SizeChangedEventArgs args) => DrawPreview();

    private void DrawPreview()
    {
        Preview.Children.Clear();
        if (candidate is not { } preset || Preview.ActualWidth <= 80 || Preview.ActualHeight <= 30)
            return;

        var response = new EqResponse(preset.Bands, sampleRate);
        const double left = 35, top = 10, minHz = 20;
        double width = Preview.ActualWidth - left - 12, height = Preview.ActualHeight - top - 23;
        double maxHz = Math.Min(20000, sampleRate * 0.499);
        double xRange = Math.Log(maxHz / minHz);
        int samples = Math.Clamp((int)width, 80, 420);
        var gains = Enumerable.Range(0, samples + 1).Select(i =>
            response.GainAt(minHz * Math.Exp(xRange * i / samples), EqChannel.All) + preset.PreampDb).ToArray();
        double scale = Math.Max(12, Math.Ceiling(gains.Select(gain => Math.Abs(gain)).Max() / 6) * 6);
        var grid = new SolidColorBrush(Color.FromRgb(51, 65, 59));
        double X(double hz) => left + width * Math.Log(hz / minHz) / xRange;
        double Y(double db) => top + height * (scale - db) / (2 * scale);

        foreach (double value in new[] { -scale, 0, scale })
        {
            double y = Y(value);
            Preview.Children.Add(new Line { X1 = left, X2 = left + width, Y1 = y, Y2 = y, Stroke = grid });
            AddPlotLabel($"{value:+0;−0;0}", 4, y - 6);
        }
        foreach (double hz in new[] { 20.0, 100, 1000, 10000 }.Where(hz => hz <= maxHz))
        {
            double x = X(hz);
            Preview.Children.Add(new Line { X1 = x, X2 = x, Y1 = top, Y2 = top + height, Stroke = grid });
            AddPlotLabel(hz < 1000 ? $"{hz:0}" : $"{hz / 1000:0}к", x - 5, top + height + 4);
        }
        AddPlotLabel("Гц", Preview.ActualWidth - 24, top + height + 4);
        var curve = new Polyline { Stroke = (Brush)FindResource("Accent"), StrokeThickness = 1.8 };
        for (int i = 0; i <= samples; i++)
            curve.Points.Add(new Point(left + width * i / samples, Y(gains[i])));
        Preview.Children.Add(curve);
    }

    private void AddPlotLabel(string label, double x, double y)
    {
        var text = new TextBlock { Text = label, FontSize = 10, Foreground = (Brush)FindResource("Secondary") };
        Canvas.SetLeft(text, x);
        Canvas.SetTop(text, y);
        Preview.Children.Add(text);
    }

    private static double? ParseNumber(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if ((double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
             double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) &&
            double.IsFinite(value) && value > 0)
            return value;
        throw new ArgumentException($"Укажите {label} положительным числом или оставьте поле пустым.");
    }

    private static string DisplayNumber(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? "";

    private static T? GetChoice<T>(ComboBox box) => box.SelectedItem is Choice<T> item ? item.Value : default;

    private static void Select<T>(ComboBox box, T value) => box.SelectedItem = box.Items.Cast<Choice<T>>()
        .FirstOrDefault(item => EqualityComparer<T>.Default.Equals(item.Value, value));
}
