using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ProAtmos.Direct;
using ProAtmos.Localization;

namespace ProAtmos.Desktop;

internal sealed record HeadphoneDialogResult(HeadphoneProfile? Profile, double BassDb);

internal sealed partial class HeadphoneDialog : Window
{
    private sealed record ProductRow(CatalogProduct Product, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed record PresetRow(HeadphoneCorrection Value, bool Approximate, int? Position, bool Saved = false)
    {
        public override string ToString() => string.Join(" · ", new[]
        {
            Saved ? T("SavedRevision") : null, Approximate ? T("Approximate") : null, Value.Author,
            Position is int step ? T("StockPosition", step) : Value.Details
        }.Where(value => !string.IsNullOrWhiteSpace(value))) is { Length: > 0 } text ? text : Value.Id;
    }

    private const int PageSize = 100;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private HeadphoneProfile? original;
    private HeadphoneCatalog? catalog;
    private CatalogProduct? product;
    private IReadOnlyList<CatalogProduct> matches = [];
    private HashSet<string> duplicateNames = [];
    private int page, sampleRate;
    private int auditionRevision;
    private bool syncing, editing, manuallyNamed, closed;
    private bool auditionedA, auditionedB, auditionRunning;
    private bool? playingBefore;
    private string? catalogId;
    private Func<HeadphoneCorrection?, double, bool?, Task>? audition;

    public HeadphoneDialog()
    {
        InitializeComponent();
        Products.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ProductRow>((row, _) =>
            new TextBlock { Text = row?.Text, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
        Presets.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PresetRow>((row, _) =>
            new TextBlock { Text = row?.ToString(), TextWrapping = TextWrapping.Wrap });
        Driver.ItemsSource = Enum.GetNames<HeadphoneDriverType>().Select(name => T("Driver." + name)).ToArray();
        Pads.ItemsSource = Enum.GetNames<HeadphonePads>().Select(name => T("Pads." + name)).ToArray();
        LeftPosition.ItemsSource = RightPosition.ItemsSource = Enumerable.Range(0, 5).Select(index => T("Position." + index)).ToArray();
        SearchBox.TextChanged += (_, _) => { searchDelay.Stop(); searchDelay.Start(); };
        searchDelay.Tick += (_, _) => RunSearch();
        BrandBox.SelectionChanged += (_, _) => { if (!syncing) RunSearch(); };
        OnlyWithPreset.IsCheckedChanged += (_, _) => RunSearch();
        Products.SelectionChanged += (_, _) =>
        {
            if (!syncing && Products.SelectedItem is ProductRow selected)
                ChooseProduct(selected.Product);
        };
        Previous.Click += (_, _) => { if (page > 0) { page--; ShowPage(); } };
        Next.Click += (_, _) => { if ((page + 1) * PageSize < matches.Count) { page++; ShowPage(); } };
        Manual.Click += (_, _) => BeginManual();
        Model.TextChanged += (_, _) =>
        {
            if (syncing || !manuallyNamed) return;
            string? nextId = original?.Model == ModelName ? OriginalId
                : ModelName == HeadphonePresets.DemoModel ? HeadphonePresets.DemoProductId : null;
            if (catalogId != nextId)
            {
                catalogId = nextId;
                LoadPresets(approximation: SavedApproximation(ModelName == original?.Model ? original : null));
                CandidateChanged();
            }
            else UpdateActions(ProposedTuning);
        };
        Pads.SelectionChanged += (_, _) => PhysicalChanged();
        LeftPosition.SelectionChanged += (_, _) => PhysicalChanged();
        RightPosition.SelectionChanged += (_, _) => PhysicalChanged();
        TrySimilar.IsCheckedChanged += (_, _) => PhysicalChanged();
        Presets.SelectionChanged += (_, _) =>
        {
            if (syncing) return;
            LoadStrength(Candidate);
            syncing = true;
            UsePreset.IsChecked = Candidate is not null;
            syncing = false;
            CandidateChanged();
        };
        UsePreset.IsCheckedChanged += (_, _) => CandidateChanged();
        Strength.ValueChanged += (_, _) => CandidateChanged();
        Bass.ValueChanged += (_, _) => CandidateChanged();
        Preview.SizeChanged += (_, _) => DrawPreview(ProposedTuning);
        OpraLink.Click += (_, _) => OpenSource("https://github.com/opra-project/OPRA");
        Source.Click += (_, _) => OpenSource(Candidate?.SourceUrl);
        MeasurementSource.Click += (_, _) => OpenSource(Candidate is { } candidate ? HeadphoneReference.SourceUrl(candidate.Id) : null);
        Manufacturer.Click += (_, _) => OpenSource(product?.ManufacturerUrl);
        Refresh.Click += async (_, _) => await LoadCatalog(update: true);
        Save.Click += (_, _) => SaveProfile();
        Cancel.Click += (_, _) => Close();
        Unlink.Click += (_, _) => Close(new HeadphoneDialogResult(null, 0));
        ListenBefore.Click += async (_, _) => await ListenAsync(true);
        ListenAfter.Click += async (_, _) => await ListenAsync(false);
        RestoreAudio.Click += async (_, _) => await ListenAsync(null);
        KeyDown += DialogKeyDown;
        Opened += async (_, _) => { SearchBox.Focus(); await LoadCatalog(update: false); };
        Closed += (_, _) =>
        {
            closed = true;
            searchDelay.Stop();
            lifetime.Cancel();
            lifetime.Dispose();
        };
    }

    internal static Task<HeadphoneDialogResult?> EditAsync(Window owner, HeadphoneProfile? current, int sampleRate,
        double bassDb, Func<HeadphoneCorrection?, double, bool?, Task>? audition)
    {
        var dialog = new HeadphoneDialog { original = current, sampleRate = sampleRate, audition = audition, syncing = true };
        dialog.Bass.Value = bassDb;
        dialog.catalogId = dialog.OriginalId;
        dialog.manuallyNamed = current is not null && dialog.catalogId is null;
        dialog.editing = current is not null;
        dialog.Unlink.IsVisible = current is not null;
        dialog.LoadFields(current?.Model ?? "", current);
        dialog.LoadPresets(approximation: SavedApproximation(current));
        dialog.ShowPreset();
        return dialog.ShowDialog<HeadphoneDialogResult?>(owner);
    }

    private string ModelName => (Model.Text ?? "").Trim();
    private string? OriginalId => original?.CatalogProductId ??
        (original?.Model == HeadphonePresets.DemoModel ? HeadphonePresets.DemoProductId : null);
    private bool PhysicalRequired => catalogId is not null && HeadphonePresets.RequiresPhysicalSettings(catalogId);
    private HeadphoneCorrection? Candidate => (Presets.SelectedItem as PresetRow)?.Value;
    private int StrengthPercent => (int)Math.Round(Strength.Value);
    private static int? SliderPosition(ComboBox box) => box.SelectedIndex is >= 1 and <= 4 ? box.SelectedIndex : null;
    private HeadphonePads PadType => (HeadphonePads)Math.Max(0, Pads.SelectedIndex);
    private static string T(string key, params object?[] values) => UiLanguage.Text("Phones." + key, values);
    private static bool SavedApproximation(HeadphoneProfile? profile) =>
        (profile?.Correction ?? profile?.RememberedCorrection)?.ApproximateMatch == true;

    private async Task LoadCatalog(bool update)
    {
        Refresh.IsEnabled = false;
        SetMessage(T(update ? "Updating" : "Loading"));
        try
        {
            var nextCatalog = update ? await HeadphonePresets.RefreshCatalogAsync(lifetime.Token)
                                     : await HeadphonePresets.LoadCatalogAsync(lifetime.Token);
            if (closed) return;
            var selected = BuildCorrection();
            bool enabled = UsePreset.IsChecked == true;
            catalog = nextCatalog;
            string? oldBrand = BrandBox.SelectedIndex > 0 ? BrandBox.SelectedItem as string : null;
            syncing = true;
            BrandBox.ItemsSource = new[] { T("AllBrands") }.Concat(catalog.Brands).ToArray();
            BrandBox.SelectedIndex = oldBrand is not null && catalog.Brands.Contains(oldBrand)
                ? Array.IndexOf(BrandBox.ItemsSource.Cast<string>().ToArray(), oldBrand) : 0;
            syncing = false;
            if (!manuallyNamed)
                product = catalog.FindProduct(catalogId);
            Model.IsReadOnly = !manuallyNamed;
            ToolTip.SetTip(OpraLink, T("OpraVersion", catalog.Revision));
            RunSearch();
            LoadPresets(selected, enabled);
            ShowPreset();
            SetMessage("");
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException)
        {
            if (!closed)
                SetMessage(T(catalog is null ? "CatalogUnavailable" : "UpdateFailed"));
        }
        finally
        {
            if (!closed) Refresh.IsEnabled = true;
        }
    }

    private void RunSearch()
    {
        searchDelay.Stop();
        page = 0;
        matches = catalog?.Search(SearchBox.Text ?? "", BrandBox.SelectedIndex > 0 ? BrandBox.SelectedItem as string : null,
            OnlyWithPreset.IsChecked == true) ?? [];
        duplicateNames = matches.GroupBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ShowPage();
    }

    private void ShowPage()
    {
        int offset = page * PageSize;
        var rows = matches.Skip(offset).Take(PageSize).Select(model =>
        {
            string text = model.DisplayName + (model.Presets.Count == 0 ? " · " + T("NoPreset") : "");
            if (duplicateNames.Contains(model.DisplayName))
                text += " · " + model.Id;
            return new ProductRow(model, text);
        }).ToArray();
        syncing = true;
        Products.ItemsSource = rows;
        Products.SelectedItem = rows.FirstOrDefault(row => row.Product.Id == catalogId);
        syncing = false;
        MatchCount.Text = rows.Length == 0 ? T("NoMatches") : T("MatchCount", offset + 1, offset + rows.Length, matches.Count);
        Previous.IsVisible = Next.IsVisible = matches.Count > PageSize;
        Previous.IsEnabled = page > 0;
        Next.IsEnabled = offset + rows.Length < matches.Count;
    }

    private void ChooseProduct(CatalogProduct choice)
    {
        if (product?.Id == choice.Id && !manuallyNamed) return;
        product = choice;
        catalogId = choice.Id;
        manuallyNamed = false;
        editing = true;
        var existing = OriginalId == choice.Id ? original : null;
        LoadFields(choice.DisplayName, existing);
        LoadPresets(approximation: SavedApproximation(existing));
        CandidateChanged();
        ModelView.ScrollToHome();
        SetMessage("");
    }

    private void BeginManual()
    {
        string entered = (SearchBox.Text ?? "").Trim();
        string name = entered.Length > 0 ? entered : ModelName;
        var existing = name == original?.Model ? original : null;
        product = null;
        manuallyNamed = editing = true;
        catalogId = existing is not null ? OriginalId :
            name == HeadphonePresets.DemoModel ? HeadphonePresets.DemoProductId : null;
        Products.SelectedItem = null;
        LoadFields(name, existing);
        LoadPresets(approximation: SavedApproximation(existing));
        CandidateChanged();
        Specifications.IsExpanded = true;
        Model.Focus();
        Model.SelectAll();
        SetMessage("");
    }

    private void LoadFields(string name, HeadphoneProfile? existing)
    {
        syncing = true;
        Model.Text = name;
        Model.IsReadOnly = !manuallyNamed;
        ToolTip.SetTip(Model, manuallyNamed ? null : name);
        Impedance.Text = (existing is null ? product?.ImpedanceOhms : existing.ImpedanceOhms)?.ToString(CultureInfo.CurrentCulture);
        Diameter.Text = (existing is null ? product?.DriverDiameterMm : existing.DriverDiameterMm)?.ToString(CultureInfo.CurrentCulture);
        Driver.SelectedIndex = (int)(existing?.DriverType ?? product?.DriverType ?? HeadphoneDriverType.Unknown);
        Pads.SelectedIndex = (int)(existing?.Pads ?? HeadphonePads.Unknown);
        LeftPosition.SelectedIndex = existing?.LeftSlider ?? 0;
        RightPosition.SelectedIndex = existing?.RightSlider ?? 0;
        syncing = false;
    }

    private void PhysicalChanged()
    {
        if (syncing) return;
        LoadPresets(BuildCorrection(), UsePreset.IsChecked == true);
        CandidateChanged();
    }

    private void LoadPresets(HeadphoneCorrection? preferred = null, bool enablePreferred = false, bool? approximation = null)
    {
        var sourceProduct = product ?? catalog?.FindProduct(catalogId);
        bool sameModel = catalogId == OriginalId && (catalogId is not null || ModelName == original?.Model);
        int? left = SliderPosition(LeftPosition), right = SliderPosition(RightPosition);
        bool Exact(string id) => catalogId is not null && HeadphonePresets.IsCompatible(catalogId, id, PadType, left, right);
        bool Approximate(string id) => catalogId is not null &&
            HeadphonePresets.CanTryApproximate(catalogId, id, PadType, left, right);
        var saved = sameModel ? original?.Correction ?? original?.RememberedCorrection : null;
        bool canApproximate = sourceProduct?.Presets.Any(p => Approximate(p.Id)) == true ||
            saved is not null && Approximate(saved.Id);
        bool includeApproximation = canApproximate && (approximation ?? TrySimilar.IsChecked == true);
        bool Allowed(string id) => Exact(id) || includeApproximation && Approximate(id);
        PresetRow Row(HeadphoneCorrection value, bool stored = false) => new(value, includeApproximation && Approximate(value.Id),
            catalogId is null ? null : HeadphonePresets.RequiredPosition(catalogId, value.Id), stored);
        var rows = sourceProduct?.Presets.Where(p => Allowed(p.Id)).Select(p => Row(p.Correction)).ToList() ?? [];
        if (saved is not null && Allowed(saved.Id) && !rows.Any(p => SameFilters(p.Value, saved)))
            rows.Add(Row(saved, true));
        if (preferred is not null && Allowed(preferred.Id) && !rows.Any(p => SameFilters(p.Value, preferred)))
            rows.Add(Row(preferred, true));
        var prior = preferred ?? saved;
        var selected = rows.FirstOrDefault(p => SameFilters(p.Value, prior))
            ?? rows.FirstOrDefault(p => p.Value.Id == (sameModel ? original?.SelectedPresetId : null));
        syncing = true;
        TrySimilar.IsVisible = canApproximate;
        TrySimilar.IsChecked = includeApproximation;
        SimilarLabel.Text = PhysicalRequired && left == right && left is int position ?
            T("TryStockPosition", position) : T("TryApproximate");
        Presets.ItemsSource = rows;
        Presets.SelectedItem = selected;
        bool sameSelection = selected is not null && SameFilters(selected.Value, prior) &&
            selected.Approximate == prior?.ApproximateMatch;
        if (!sameSelection || preferred is null)
            Strength.Value = sameSelection ? prior!.EffectiveStrengthPercent : selected?.Approximate == true ? 25 : 50;
        UsePreset.IsChecked = sameSelection && (preferred is not null ? enablePreferred : original?.Correction is not null);
        syncing = false;
        Details.IsVisible = editing;
        EmptyHint.IsVisible = !editing;
        SliderPositions.IsVisible = PhysicalRequired;
        Manufacturer.IsVisible = product?.ManufacturerUrl is not null;
    }

    private static bool SameFilters(HeadphoneCorrection? a, HeadphoneCorrection? b) =>
        a is not null && b is not null && a.Id == b.Id && a.Revision == b.Revision && a.PreampDb == b.PreampDb &&
        a.Bands.SequenceEqual(b.Bands);

    private void LoadStrength(HeadphoneCorrection? selected)
    {
        var row = Presets.SelectedItem as PresetRow;
        var saved = catalogId == OriginalId ? original?.Correction ?? original?.RememberedCorrection : null;
        syncing = true;
        Strength.Value = row is not null && row.Approximate == saved?.ApproximateMatch && SameFilters(saved, selected)
            ? saved!.EffectiveStrengthPercent : row?.Approximate == true ? 25 : 50;
        syncing = false;
    }

    private HeadphoneCorrection? BuildCorrection() => Presets.SelectedItem is PresetRow row ? row.Value with
    {
        StrengthPercent = StrengthPercent == 100 ? null : StrengthPercent,
        ApproximateMatch = row.Approximate
    } : null;

    private DirectEffectSettings ProposedTuning => new(Spatial: false,
        HeadphoneCorrection: UsePreset.IsChecked == true ? BuildCorrection() : null, HeadphoneBassDb: Bass.Value);

    private bool NeedsComparison(HeadphoneCorrection? candidate) =>
        candidate is { ApproximateMatch: true, EffectiveStrengthPercent: > 0 } &&
        !(original?.Correction is { ApproximateMatch: true } old && SameFilters(candidate, old) &&
            candidate.EffectiveStrengthPercent == old.EffectiveStrengthPercent);

    private void ShowPreset()
    {
        var selected = BuildCorrection();
        Presets.IsVisible = Presets.ItemCount != 0;
        UsePreset.IsVisible = StrengthControls.IsVisible = selected is not null;
        UsePreset.IsEnabled = audition is not null || !NeedsComparison(selected);
        if (!UsePreset.IsEnabled && UsePreset.IsChecked == true)
        {
            syncing = true;
            UsePreset.IsChecked = false;
            syncing = false;
        }
        Strength.IsEnabled = UsePreset.IsChecked == true && (audition is not null || selected?.ApproximateMatch != true);
        StrengthValue.Text = T("Percent", StrengthPercent);
        BassValue.Text = T("ValueDb", Bass.Value);
        Source.IsVisible = selected?.SourceUrl is not null;
        var tuning = ProposedTuning;
        Preview.IsVisible = PreviewLegend.IsVisible = tuning.HasHeadphoneTuning;
        PresetDescription.Text = tuning.HeadphoneCorrection is { EffectiveStrengthPercent: > 0 } active ? DescribePreset(active) :
            selected is not null ? T("InactivePreset") :
            Presets.ItemCount > 0 ? T("PickMatching") :
            PhysicalRequired ? T("NoVariant") : T("NoCorrection");
        if (selected is not null)
            ToolTip.SetTip(Source, selected.SourceUrl);
        DrawPreview(tuning);
        UpdateActions(tuning);
    }

    private string DescribePreset(HeadphoneCorrection selected)
    {
        string? description = selected.Details;
        string details = string.IsNullOrWhiteSpace(description) ? "" : description + Environment.NewLine;
        string preamp = sampleRate > 1000 ? T("PresetPreamp", selected.EffectivePreampDb, sampleRate) :
            T("PresetReferencePreamp", selected.EffectivePreampDb, 48000);
        string notice = !selected.ApproximateMatch ? "VerifyVariant" : PhysicalRequired ? "StockApproximation" : "ApproximateNotice";
        return details + preamp + Environment.NewLine + T(notice);
    }

    private void CandidateChanged()
    {
        if (syncing || closed) return;
        ++auditionRevision;
        auditionedA = auditionedB = false;
        ShowPreset();
        if (playingBefore.HasValue && !auditionRunning) _ = ListenAsync(null);
    }

    private void UpdateActions(DirectEffectSettings tuning)
    {
        bool mustCompare = NeedsComparison(tuning.HeadphoneCorrection) && !(auditionedA && auditionedB);
        ListenControls.IsVisible = editing;
        ListenBefore.IsEnabled = ListenAfter.IsEnabled = tuning.HasHeadphoneTuning && audition is not null && !auditionRunning;
        ListenBefore.Classes.Set("chosen", playingBefore is true);
        ListenAfter.Classes.Set("chosen", playingBefore is false);
        CompareActions.IsVisible = audition is not null && (tuning.HasHeadphoneTuning || playingBefore.HasValue || auditionRunning);
        RestoreAudio.IsVisible = playingBefore.HasValue;
        RestoreAudio.IsEnabled = !auditionRunning;
        Cancel.IsEnabled = Unlink.IsEnabled = !auditionRunning;
        Save.IsEnabled = editing && ModelName.Length > 0 && !auditionRunning && !mustCompare;
        ListenStatus.Text = auditionRunning ? T("ListenSwitching") :
            !UsePreset.IsEnabled ? T("StoreWithoutAudition") :
            !tuning.HasHeadphoneTuning ? T("NothingToCompare") :
            audition is null ? T("EnableForListen") :
            playingBefore is bool before ? T(before ? "PlayingBefore" : "PlayingAfter") :
            mustCompare ? T("CompareFirst") : T("CompareOnOutput");
    }

    private async Task ListenAsync(bool? before)
    {
        if (audition is null || auditionRunning) return;
        var tuning = ProposedTuning;
        if (before.HasValue && !tuning.HasHeadphoneTuning) return;
        int started = auditionRevision;
        auditionRunning = true;
        UpdateActions(tuning);
        try
        {
            await audition(tuning.HeadphoneCorrection, tuning.HeadphoneBassDb, before);
            playingBefore = before;
            if (started == auditionRevision && before is bool bypass)
            {
                if (bypass) auditionedA = true;
                else auditionedB = true;
            }
            if (!closed) SetMessage("");
        }
        catch (Exception ex)
        {
            if (!closed) SetMessage(T("ListenFailed", ex.Message));
        }
        finally
        {
            auditionRunning = false;
            if (!closed)
            {
                UpdateActions(ProposedTuning);
                if (started != auditionRevision && playingBefore.HasValue) await ListenAsync(null);
            }
        }
    }

    private void DrawPreview(DirectEffectSettings tuning)
    {
        Preview.Children.Clear();
        var reference = tuning.HeadphoneCorrection is { EffectiveStrengthPercent: > 0 } correction ?
            HeadphoneReference.Find(correction.Id, correction.Bands) : null;
        MeasurementSource.IsVisible = reference is not null;
        PreviewLegend.Text = reference is null ? T("CurveLegend") : T("MeasurementLegend");
        if (!Preview.IsVisible || Preview.Bounds.Width < 80 || Preview.Bounds.Height < 40) return;
        int rate = sampleRate > 1000 ? sampleRate : 48000;
        var response = new EqResponse(tuning.GetHeadphoneBands(), rate);
        const double left = 32, top = 11, minHz = 20;
        double width = Preview.Bounds.Width - left - 24, height = Preview.Bounds.Height - top - 18;
        double maxHz = Math.Min(20000, rate * .499);
        double range = Math.Log(maxHz / minHz);
        int steps = Math.Clamp((int)(width / 2), 80, 320);
        double Gain(double hz) => response.GainAt(hz, EqChannel.All);
        var filter = Enumerable.Range(0, steps + 1).Select(i => minHz * Math.Exp(range * i / steps))
            .Select(hz => (Hz: hz, Db: Gain(hz))).ToArray();
        var measured = reference?.Where(point => point.Hz <= maxHz).Select(point => (point.Hz, Db: point.MeasuredDb)).ToArray() ?? [];
        var predicted = measured.Select(point => (point.Hz, Db: point.Db + Gain(point.Hz))).ToArray();
        double peak = filter.Concat(measured).Concat(predicted).Max(point => Math.Abs(point.Db));
        double scale = Math.Max(12, Math.Ceiling(peak / 6) * 6);
        double Y(double db) => top + (1 - db / scale) * height / 2;
        double X(double hz) => left + width * Math.Log(hz / minHz) / range;
        foreach (double db in new[] { -scale, 0, scale })
        {
            AddLine(new(left, Y(db)), new(left + width, Y(db)));
            AddLabel(db.ToString("+0;−0;0", UiLanguage.Culture), 1, Y(db) - 6);
        }
        foreach (double hz in new[] { 20.0, 100, 1000, 10000 }.Where(hz => hz <= maxHz))
        {
            double x = X(hz);
            AddLine(new(x, top), new(x, top + height));
            AddLabel(hz >= 1000 ? T("KiloTick", hz / 1000) : hz.ToString("g", UiLanguage.Culture), x - 4, top + height);
        }
        AddLabel(T("Db"), 16, 0);
        AddLabel(T("Hz"), Preview.Bounds.Width - 22, top + height);
        AddCurve(measured, "#B1C3D7", false);
        AddCurve(predicted, "#FFC66A", false);
        AddCurve(filter, "#53E2CF", measured.Length != 0);

        void AddCurve((double Hz, double Db)[] points, string color, bool dashed)
        {
            if (points.Length < 2) return;
            var curve = new Polyline { Stroke = Brush.Parse(color), StrokeThickness = 1.6 };
            if (dashed) curve.StrokeDashArray = [3, 3];
            foreach (var point in points) curve.Points.Add(new(X(point.Hz), Y(point.Db)));
            Preview.Children.Add(curve);
        }
    }

    private void AddLine(Point start, Point end) => Preview.Children.Add(new Line
        { StartPoint = start, EndPoint = end, Stroke = Brush.Parse("#26435D"), StrokeThickness = 1 });

    private void AddLabel(string text, double x, double y)
    {
        var label = new TextBlock { Text = text, FontSize = 10, Foreground = Brush.Parse("#BDCEE0") };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        Preview.Children.Add(label);
    }

    private void SaveProfile()
    {
        if (!Save.IsEnabled) return;
        try
        {
            var tuning = ProposedTuning;
            var candidate = tuning.HeadphoneCorrection ?? BuildCorrection();
            string? selectedId = candidate?.Id;
            if (selectedId is null && !SavedApproximation(original) &&
                original?.SelectedPresetId is { } storedId && catalogId == OriginalId &&
                catalogId is not null && HeadphonePresets.IsCompatible(catalogId, storedId, PadType,
                    SliderPosition(LeftPosition), SliderPosition(RightPosition)))
                selectedId = storedId;
            var existing = catalogId == OriginalId && (catalogId is not null || original?.Model == ModelName) ? original : null;
            var profile = new HeadphoneProfile(ModelName, Parse(Impedance.Text, T("Impedance")), Parse(Diameter.Text, T("Diameter")),
                (HeadphoneDriverType)Math.Max(0, Driver.SelectedIndex), PadType,
                PhysicalRequired ? SliderPosition(LeftPosition) : existing?.LeftSlider,
                PhysicalRequired ? SliderPosition(RightPosition) : existing?.RightSlider,
                tuning.HeadphoneCorrection, catalogId, selectedId, tuning.HeadphoneCorrection is null ? candidate : null);
            profile.Validate();
            Close(new HeadphoneDialogResult(profile, tuning.HeadphoneBassDb));
        }
        catch (ArgumentException error)
        {
            Specifications.IsExpanded = true;
            SetMessage(error.Message);
        }
    }

    private static double? Parse(string? text, string field)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && value > 0 && double.IsFinite(value)) return value;
        throw new ArgumentException(T("InvalidNumber", field));
    }

    private void OpenSource(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try { using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            SetMessage(T("SourceFailed"));
        }
    }

    private void SetMessage(string value)
    {
        Message.Text = value;
        Message.IsVisible = value.Length != 0;
    }

    private void DialogKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape) { Close(); args.Handled = true; }
        else if (args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            args.Handled = true;
        }
        else if (SearchBox.IsFocused && args.Key is Key.Enter or Key.Down)
        {
            if (args.Key == Key.Enter || searchDelay.IsEnabled) RunSearch();
            if (Products.SelectedItem is null && Products.ItemCount != 0) Products.SelectedIndex = 0;
            if (Products.SelectedItem is not null) Products.Focus();
            args.Handled = true;
        }
    }
}
