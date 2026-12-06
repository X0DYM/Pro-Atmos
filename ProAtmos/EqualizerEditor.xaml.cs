using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using ProAtmos.Audio;
using ProAtmos.Direct;

namespace ProAtmos;

public partial class EqualizerEditor : UserControl
{
    private const int QuickBandCount = 3;
    private static readonly string[] QuickBandNames = ["Бас", "Середина", "Верх"];

    private sealed record Choice<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record BandChoice(int Index, int Number, EqBand Band)
    {
        public override string ToString() => Index < QuickBandCount
            ? $"{QuickBandNames[Index]} · {Band.FrequencyHz:0.##} Гц"
            : $"{Number} · {Band.FrequencyHz:0.##} Гц";
    }

    private AudioEndpoint? endpoint;
    private HeadphoneCorrection? appliedCorrection;
    private EqChannel selectedChannel;
    private readonly List<DirectEffectSettings> undo = [];
    private readonly Stack<DirectEffectSettings> redo = new();
    private readonly DispatcherTimer audition = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer spectrumTicks = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly float[] spectrumBins = new float[EndpointSpectrum.BinCount];
    private EndpointSpectrum? spectrum;
    private EndpointSpectrumState lastSpectrumState;
    private DirectEffectSettings lastAudition = new();
    private DirectEffectSettings? dragOrigin;
    private DirectEffectSettings? masterDragOrigin;
    private Point dragStart;
    private Vector dragOffset;
    private int dragIndex = -1;
    private bool ready;
    private bool updating;
    private string responseCaption = "";
    private Window? owner;
    private EqChannel[] liveChannels = [];

    internal DirectEffectSettings CurrentSettings { get; private set; } = new();
    internal string? EndpointId => endpoint?.Id;
    private EqBand[] AdditionalBands => CurrentSettings.Bands ?? [];
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;
    internal event Action<DirectEffectSettings>? SettingsChanged;
    internal event Action? HistoryChanged;

    public EqualizerEditor()
    {
        InitializeComponent();
        TypeBox.ItemsSource = Enum.GetValues<EqBandType>()
            .Select(type => new Choice<EqBandType>(type, Describe(type))).ToArray();
        audition.Tick += (_, _) => Publish();
        spectrumTicks.Tick += ReadSpectrum;
        Loaded += EditorLoaded;
        Unloaded += EditorUnloaded;
        ready = true;
        LoadChannels(-1);
        IsEnabled = false;
    }

    internal void SetContext(AudioEndpoint? output, DirectEffectSettings settings, bool correctionActive,
        bool preserveHistory = false)
    {
        Flush();
        bool sameOutput = endpoint?.Id == output?.Id;
        bool spectrumChanged = endpoint != output;
        endpoint = output;
        if (!preserveHistory || !sameOutput)
        {
            undo.Clear();
            redo.Clear();
        }
        if (!sameOutput)
            selectedChannel = EqChannel.All;
        CurrentSettings = lastAudition = settings;
        appliedCorrection = correctionActive ? settings.HeadphoneCorrection : null;
        IsEnabled = output is not null;
        ShowMaster();
        EditorStatus.Text = "";
        LoadChannels(sameOutput ? SelectedIndex : -1);
        HistoryChanged?.Invoke();
        if (spectrumChanged)
            RefreshSpectrum();
    }

    internal void SetAppliedCorrection(HeadphoneCorrection? correction)
    {
        if (ReferenceEquals(appliedCorrection, correction) ||
            appliedCorrection is { } current && correction is not null &&
            current.Bands.SequenceEqual(correction.Bands))
        {
            appliedCorrection = correction;
            return;
        }
        appliedCorrection = correction;
        RefreshGraph();
    }

    internal void Flush()
    {
        CompleteDrag();
        CompleteMasterDrag();
        if (MasterBox.IsKeyboardFocused)
            StoreMaster();
        else if (Keyboard.FocusedElement is TextBox focused &&
            (focused == FrequencyBox || focused == GainBox || focused == QualityBox))
            EditNumericField(focused);
        Publish();
    }

    private EqChannel SelectedChannel => selectedChannel;
    private BandChoice? SelectedBand => BandBox.SelectedItem as BandChoice;
    private int SelectedIndex => SelectedBand?.Index ?? -1;

    private static string Describe(EqBandType type) => type switch
    {
        EqBandType.Peak => "Пиковый",
        EqBandType.LowShelf => "Нижняя полка",
        EqBandType.HighShelf => "Верхняя полка",
        EqBandType.HighPass => "Срез низких частот",
        EqBandType.LowPass => "Срез высоких частот",
        _ => type.ToString()
    };

    private static string Describe(EqChannel channel) => channel switch
    {
        EqChannel.All => "Все каналы",
        EqChannel.Left => "Левый",
        EqChannel.Right => "Правый",
        EqChannel.Center => "Центр",
        EqChannel.Lfe => "Низкочастотный канал (LFE)",
        EqChannel.BackLeft => "Задний левый",
        EqChannel.BackRight => "Задний правый",
        EqChannel.FrontLeftOfCenter => "Передний левее центра",
        EqChannel.FrontRightOfCenter => "Передний правее центра",
        EqChannel.BackCenter => "Задний центральный",
        EqChannel.SideLeft => "Боковой левый",
        EqChannel.SideRight => "Боковой правый",
        EqChannel.TopCenter => "Верхний центральный",
        EqChannel.TopFrontLeft => "Верхний передний левый",
        EqChannel.TopFrontCenter => "Верхний передний центральный",
        EqChannel.TopFrontRight => "Верхний передний правый",
        EqChannel.TopBackLeft => "Верхний задний левый",
        EqChannel.TopBackCenter => "Верхний задний центральный",
        EqChannel.TopBackRight => "Верхний задний правый",
        _ => channel.ToString()
    };

    private static bool HasGain(EqBandType type) => type is not (EqBandType.HighPass or EqBandType.LowPass);
    private static string Format(double value) => value.ToString("0.###############", CultureInfo.CurrentCulture);

    private void LoadChannels(int selection)
    {
        int mask = endpoint?.ChannelMask ?? 0;
        if (mask == 0 && endpoint?.Channels == 2)
            mask = 3;
        var channelValues = Enum.GetValues<EqChannel>();
        liveChannels = channelValues.Where(channel => (mask & (int)channel) != 0).ToArray();
        var choices = AvailableChannels().Select(channel => new Choice<EqChannel>(channel, Describe(channel))).ToArray();
        if (!choices.Any(choice => choice.Value == SelectedChannel))
            selectedChannel = EqChannel.All;
        updating = true;
        try
        {
            if (ChannelBox.ItemsSource is not Choice<EqChannel>[] previous || !previous.SequenceEqual(choices))
                ChannelBox.ItemsSource = choices;
            ChannelBox.SelectedIndex = Array.FindIndex(choices, choice => choice.Value == SelectedChannel);
        }
        finally { updating = false; }
        RefreshBandList(selection);
    }

    private IEnumerable<EqChannel> AvailableChannels() =>
        Enum.GetValues<EqChannel>().Where(channel => channel == EqChannel.All ||
            liveChannels.Contains(channel) || AdditionalBands.Any(band => band.Channel == channel));

    private void ChannelChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || updating || ChannelBox.SelectedItem is not Choice<EqChannel> choice)
            return;
        Flush();
        selectedChannel = choice.Value;
        EditorStatus.Text = "";
        RefreshBandList(-1);
    }

    private void AddBand(object sender, RoutedEventArgs args) =>
        InsertBand(new EqBand(EqBandType.Peak, 1000, 0, 1, SelectedChannel));

    private void BandChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || updating)
            return;
        EditorStatus.Text = "";
        RefreshFields();
        RefreshGraph();
    }

    private void RefreshBandList(int index)
    {
        var rows = CurrentSettings.GetBands().Select((band, i) => (band, i)).Where(entry => entry.band.Channel == SelectedChannel)
            .Select((entry, number) => new BandChoice(entry.i, number + 1, entry.band)).ToArray();
        updating = true;
        try
        {
            BandBox.ItemsSource = rows;
            BandBox.SelectedItem = rows.FirstOrDefault(row => row.Index == index) ?? rows.FirstOrDefault();
        }
        finally { updating = false; }
        RefreshFields();
        RefreshGraph();
    }

    private void RefreshFields()
    {
        updating = true;
        try
        {
            BandFields.Visibility = SelectedBand is null ? Visibility.Collapsed : Visibility.Visible;
            if (SelectedBand is not { } row)
                return;
            EqBand band = row.Band;
            TypeBox.SelectedItem = ((Choice<EqBandType>[])TypeBox.ItemsSource).First(item => item.Value == band.Type);
            FrequencyBox.Text = Format(band.FrequencyHz);
            GainBox.Text = Format(band.GainDb);
            GainBox.IsEnabled = HasGain(band.Type);
            QualityBox.Text = Format(band.Q);
            BandEnabled.IsChecked = band.Enabled;
            RemoveButton.Visibility = row.Index < QuickBandCount ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { updating = false; }
    }

    private void TypeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ready && !updating && SelectedBand is { } row && TypeBox.SelectedItem is Choice<EqBandType> type)
            ChangeBand(row.Index, row.Band with { Type = type.Value, GainDb = HasGain(type.Value) ? row.Band.GainDb : 0 });
    }

    private void BandEnabledChanged(object sender, RoutedEventArgs args)
    {
        if (ready && !updating && SelectedBand is { } row)
            ChangeBand(row.Index, row.Band with { Enabled = BandEnabled.IsChecked == true });
    }

    private void EditNumericField(TextBox field)
    {
        if (!ready || updating || SelectedBand is not { } row || !field.IsEnabled)
            return;
        if (!ReadNumber(field.Text, out double value))
        {
            EditorStatus.Text = "Введите число. Применённое значение сохранено.";
            return;
        }
        var band = field == FrequencyBox ? row.Band with { FrequencyHz = value }
            : field == GainBox ? row.Band with { GainDb = value }
            : row.Band with { Q = value };
        ChangeBand(row.Index, band);
    }

    private static bool ReadNumber(string value, out double number) =>
        double.TryParse(value.Trim().Replace(',', '.').Replace('−', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
        && double.IsFinite(number);

    private void BandInputKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && sender is TextBox field)
        {
            EditNumericField(field);
            args.Handled = true;
        }
        else if (args.Key == Key.Escape)
        {
            RefreshFields();
            EditorStatus.Text = "";
            args.Handled = true;
        }
    }

    private void BandInputLostFocus(object sender, KeyboardFocusChangedEventArgs args)
    {
        EditNumericField((TextBox)sender);
        if (!updating && EditorStatus.Text.Length != 0)
            RefreshFields();
    }

    private void MasterInputKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter)
        {
            StoreMaster();
            args.Handled = true;
        }
        else if (args.Key == Key.Escape)
        {
            MasterBox.Text = Format(CurrentSettings.GainDb);
            EditorStatus.Text = "";
            args.Handled = true;
        }
    }

    private void MasterInputLostFocus(object sender, KeyboardFocusChangedEventArgs args)
    {
        StoreMaster();
        ShowMaster();
    }

    private void StoreMaster()
    {
        if (!ready || updating)
            return;
        if (!ReadNumber(MasterBox.Text, out double gain) ||
            gain is < DirectEffectSettings.MinimumDb or > DirectEffectSettings.MaximumDb)
        {
            EditorStatus.Text = "Общий уровень должен быть от −12 до +12 дБ.";
            return;
        }
        if (CurrentSettings.GainDb != gain)
            Commit(CurrentSettings with { GainDb = gain, UsePostProcessingGain = true }, SelectedIndex);
    }

    private void ShowMaster()
    {
        MasterBox.Text = Format(CurrentSettings.GainDb);
        MasterSlider.Value = CurrentSettings.GainDb;
    }

    private void MasterSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (!ready || updating || endpoint is null || args.NewValue == CurrentSettings.GainDb)
            return;
        var next = CurrentSettings with { GainDb = args.NewValue, UsePostProcessingGain = true };
        if (masterDragOrigin is null)
        {
            Commit(next, SelectedIndex);
            return;
        }
        CurrentSettings = args.NewValue == masterDragOrigin.GainDb ? masterDragOrigin : next;
        MasterBox.Text = Format(CurrentSettings.GainDb);
        EditorStatus.Text = "";
        ShowMasterResponse();
        if (!audition.IsEnabled)
            audition.Start();
    }

    private void MasterDragStarted(object sender, DragStartedEventArgs args) => masterDragOrigin = CurrentSettings;

    private void MasterDragCompleted(object sender, DragCompletedEventArgs args) => CompleteMasterDrag();

    private void CompleteMasterDrag()
    {
        if (masterDragOrigin is not { } origin)
            return;
        masterDragOrigin = null;
        if (MasterSlider.IsMouseCaptureWithin)
            Mouse.Capture(null);
        if (!Equals(origin, CurrentSettings))
        {
            Remember(origin);
            HistoryChanged?.Invoke();
        }
        Publish();
    }

    private void RemoveBand(object sender, RoutedEventArgs args)
    {
        if (SelectedBand is not { } row)
            return;
        if (row.Index < QuickBandCount)
            ChangeBand(row.Index, row.Band with { Enabled = false });
        else
            CommitBands(AdditionalBands.Where((_, i) => i != row.Index - QuickBandCount).ToArray(), -1);
    }

    private void InsertBand(EqBand band) => CommitBands([.. AdditionalBands, band], AdditionalBands.Length + QuickBandCount);

    private void ChangeBand(int index, EqBand band)
    {
        if (CurrentSettings.GetBands()[index] != band)
            Commit(WithBand(CurrentSettings, index, band), index);
    }

    internal static DirectEffectSettings WithBand(DirectEffectSettings settings, int index, EqBand band)
    {
        if (index < QuickBandCount)
        {
            EqBand[] quick = [.. settings.GetQuickBands()];
            quick[index] = band;
            return settings with { QuickBands = quick, UseLegacyHeadroom = false };
        }
        EqBand[] advanced = [.. settings.Bands ?? []];
        advanced[index - QuickBandCount] = band;
        return settings with { Bands = advanced, UseLegacyHeadroom = false };
    }

    internal void ImportRew()
    {
        var picker = new OpenFileDialog { Filter = "Room EQ Wizard (*.txt)|*.txt", Title = "Импортировать фильтры REW" };
        if (picker.ShowDialog(owner) != true)
            return;
        try
        {
            using var input = File.OpenRead(picker.FileName);
            if (input.Length > 256 * 1024)
                throw new InvalidDataException("Выберите текстовый экспорт фильтров размером до 256 КБ.");
            using var reader = new StreamReader(input);
            var imported = RewFilterImporter.Parse(reader.ReadToEnd(), SelectedChannel);
            if (imported.Length == 0)
                throw new InvalidDataException("В файле нет активных совместимых фильтров.");
            var next = AdditionalBands.Where(band => band.Channel != SelectedChannel).Concat(imported).ToArray();
            if (CommitBands(next, -1))
                EditorStatus.Text = $"Загружено полос: {imported.Length}. Ctrl+Z восстанавливает прежние полосы.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            EditorStatus.Text = error.Message;
        }
    }

    private bool CommitBands(EqBand[] bands, int selection) => AdditionalBands.SequenceEqual(bands)
        ? Commit(CurrentSettings, selection)
        : Commit(CurrentSettings with { Bands = bands, UseLegacyHeadroom = false }, selection);

    private bool Commit(DirectEffectSettings next, int selection)
    {
        try { next.Validate(); }
        catch (ArgumentException error)
        {
            EditorStatus.Text = error.Message;
            return false;
        }
        bool changed = !Equals(CurrentSettings, next);
        bool channelBandsChanged = CurrentSettings.Bands != next.Bands;
        if (changed)
        {
            Remember(CurrentSettings);
            CurrentSettings = next;
        }
        EditorStatus.Text = "";
        if (channelBandsChanged)
            LoadChannels(selection);
        else
            RefreshBandList(selection);
        ShowMaster();
        if (changed)
        {
            HistoryChanged?.Invoke();
            Publish();
        }
        return true;
    }

    private void Remember(DirectEffectSettings state)
    {
        AddUndo(state);
        redo.Clear();
    }

    private void AddUndo(DirectEffectSettings state)
    {
        const int historyLimit = 100;
        if (undo.Count == historyLimit)
            undo.RemoveAt(0);
        undo.Add(state);
    }

    private void ConfirmReset(object sender, RoutedEventArgs args)
    {
        if (endpoint is not { } output || owner is null)
            return;
        if (MessageBox.Show(owner, $"Выход «{output.Name}». Удалить дополнительные полосы всех каналов, вернуть три основные полосы к исходным настройкам и усиление выхода к 0 дБ?",
            "Сбросить эквалайзер?", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK ||
            endpoint?.Id != output.Id)
            return;
        Flush();
        Commit(CurrentSettings with { GainDb = 0, BassDb = 0, MidDb = 0, TrebleDb = 0,
            Bands = null, QuickBands = null, UseLegacyHeadroom = false, UsePostProcessingGain = true }, -1);
    }

    internal void Undo()
    {
        Flush();
        if (undo.Count == 0)
            return;
        redo.Push(CurrentSettings);
        var previous = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        RestoreEq(previous);
    }

    internal void Redo()
    {
        Flush();
        if (!redo.TryPop(out var next))
            return;
        AddUndo(CurrentSettings);
        RestoreEq(next);
    }

    private void RestoreEq(DirectEffectSettings state)
    {
        CurrentSettings = CopyEq(CurrentSettings, state);
        ShowMaster();
        EditorStatus.Text = "";
        LoadChannels(SelectedIndex);
        HistoryChanged?.Invoke();
        Publish();
    }

    private static DirectEffectSettings CopyEq(DirectEffectSettings settings, DirectEffectSettings source) =>
        settings with { GainDb = source.GainDb, BassDb = source.BassDb, MidDb = source.MidDb,
            TrebleDb = source.TrebleDb, Bands = source.Bands, QuickBands = source.QuickBands,
            UseLegacyHeadroom = source.UseLegacyHeadroom, UsePostProcessingGain = source.UsePostProcessingGain };

    private void Publish()
    {
        audition.Stop();
        if (Equals(lastAudition, CurrentSettings))
            return;
        lastAudition = CurrentSettings;
        SettingsChanged?.Invoke(CurrentSettings);
    }

    private void PlotMouseDown(object sender, MouseButtonEventArgs args)
    {
        Point point = args.GetPosition(ResponsePlot);
        int index = ResponsePlot.BandAt(point);
        ResponsePlot.Focus();
        if (index >= 0)
        {
            BandBox.SelectedItem = ((BandChoice[])BandBox.ItemsSource).First(row => row.Index == index);
            if (ResponsePlot.CaptureMouse())
            {
                dragOrigin = CurrentSettings;
                dragIndex = index;
                dragStart = point;
                dragOffset = ResponsePlot.BandCenterOffset(index, point);
            }
        }
        else if (args.ClickCount == 2 && ResponsePlot.InPlot(point))
        {
            var (frequency, gain) = ResponsePlot.ValuesAt(point);
            InsertBand(new EqBand(EqBandType.Peak, frequency, gain, 1, SelectedChannel));
        }
        args.Handled = true;
    }

    private void PlotMouseMove(object sender, MouseEventArgs args) => MoveDraggedBand(args.GetPosition(ResponsePlot));

    private void MoveDraggedBand(Point point)
    {
        if (dragOrigin is null)
            return;
        if (Equals(dragOrigin, CurrentSettings) &&
            Math.Abs(point.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        var (frequency, gain) = ResponsePlot.ValuesAt(point + dragOffset);
        var band = dragOrigin.GetBands()[dragIndex];
        var next = band with
        {
            FrequencyHz = point.X == dragStart.X ? band.FrequencyHz : frequency,
            GainDb = point.Y == dragStart.Y || !HasGain(band.Type) ? band.GainDb : gain
        };
        if (next == CurrentSettings.GetBands()[dragIndex])
            return;
        CurrentSettings = next == band ? dragOrigin : WithBand(dragOrigin, dragIndex, next);
        FrequencyBox.Text = Format(next.FrequencyHz);
        GainBox.Text = Format(next.GainDb);
        RefreshGraph();
        if (!audition.IsEnabled)
            audition.Start();
    }

    private void PlotMouseUp(object sender, MouseButtonEventArgs args)
    {
        if (dragOrigin is not null)
        {
            MoveDraggedBand(args.GetPosition(ResponsePlot));
            CompleteDrag();
            args.Handled = true;
        }
    }

    private void PlotLostCapture(object sender, MouseEventArgs args) => CompleteDrag();

    private void CompleteDrag()
    {
        if (dragOrigin is not { } origin)
            return;
        int selection = dragIndex;
        dragOrigin = null;
        dragIndex = -1;
        if (ResponsePlot.IsMouseCaptured)
            ResponsePlot.ReleaseMouseCapture();
        if (!Equals(CurrentSettings, origin))
        {
            Remember(origin);
            HistoryChanged?.Invoke();
        }
        RefreshBandList(selection);
        Publish();
    }

    private void PlotMouseWheel(object sender, MouseWheelEventArgs args)
    {
        int index = ResponsePlot.BandAt(args.GetPosition(ResponsePlot));
        if (index < 0 || dragOrigin is not null)
            return;
        var band = CurrentSettings.GetBands()[index];
        double q = Math.Clamp(Math.Round(band.Q * Math.Pow(1.12, args.Delta / 120.0), 3), 0.1, 30);
        ChangeBand(index, band with { Q = q });
        args.Handled = true;
    }

    private void PlotKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Insert)
        {
            AddBand(sender, args);
        }
        else if (SelectedBand is { } row)
        {
            var band = row.Band;
            switch (args.Key)
            {
                case Key.Delete:
                    RemoveBand(sender, args);
                    break;
                case Key.Left:
                case Key.Right:
                    double ratio = Math.Pow(2, args.Key == Key.Right ? 1.0 / 12 : -1.0 / 12);
                    ChangeBand(row.Index, band with
                    {
                        FrequencyHz = Math.Clamp(Math.Round(band.FrequencyHz * ratio, 2), 1, 384000)
                    });
                    break;
                case Key.Up:
                case Key.Down:
                    if (HasGain(band.Type))
                        ChangeBand(row.Index, band with
                        {
                            GainDb = Math.Clamp(band.GainDb + (args.Key == Key.Up ? 0.5 : -0.5), -24, 24)
                        });
                    break;
                default:
                    return;
            }
        }
        else
            return;
        args.Handled = true;
    }

    private void EditorKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && masterDragOrigin is { } masterOrigin)
        {
            masterDragOrigin = null;
            Mouse.Capture(null);
            RestoreEq(masterOrigin);
            args.Handled = true;
            return;
        }
        if (args.Key == Key.Escape && dragOrigin is { } origin)
        {
            dragOrigin = null;
            dragIndex = -1;
            ResponsePlot.ReleaseMouseCapture();
            RestoreEq(origin);
            args.Handled = true;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control || Keyboard.FocusedElement is TextBox)
            return;
        if (args.Key is Key.Z or Key.Y)
        {
            if (args.Key == Key.Z)
                Undo();
            else
                Redo();
            args.Handled = true;
        }
    }

    private void RefreshGraph()
    {
        int rate = endpoint?.SampleRate ?? 0;
        var allBands = CurrentSettings.GetBands();
        var bands = allBands.Where(band => band.Channel == EqChannel.All || liveChannels.Contains(band.Channel)).ToArray();
        var response = rate > 20 ? new EqResponse(bands, rate) : null;
        bool showCorrection = appliedCorrection is not null && endpoint?.Channels == 2 && endpoint.ChannelMask is 0 or 3;
        EqResponse? combined = showCorrection && response is not null
            ? new EqResponse([.. bands, .. appliedCorrection!.Bands], rate) : null;
        var channels = ChannelsForPlot(bands);
        var rows = (BandChoice[])BandBox.ItemsSource;
        ResponsePlot.Update(rate, response, combined, channels,
            rows.Select(row => new EqualizerPlot.BandNode(row.Index, row.Number, allBands[row.Index],
                row.Index < QuickBandCount ? QuickBandNames[row.Index] : null)).ToArray(), SelectedIndex);
        responseCaption = response is null
            ? "Частота микшера неизвестна. АЧХ недоступна."
            : $"{rate:N0} Гц · {Legend(showCorrection, channels)}";
        if (response is not null && bands.Any(band => band.Enabled && band.FrequencyHz >= rate * 0.5))
            responseCaption += " · полосы выше предела частоты пропущены";
        if (endpoint is not null && SelectedChannel != EqChannel.All && !liveChannels.Contains(SelectedChannel))
            responseCaption += " · выбранный канал отсутствует в текущем формате";
        ShowMasterResponse();
    }

    private void ShowMasterResponse()
    {
        double offset = CurrentSettings.UsePostProcessingGain ? CurrentSettings.GainDb : 0;
        ResponsePlot.SetOutputGain(offset);
        string gain = CurrentSettings.GainDb.ToString("+0.##;−0.##;0", CultureInfo.CurrentCulture);
        ResponseStatus.Text = CurrentSettings.UsePostProcessingGain
            ? $"{responseCaption} · усиление выхода {gain} дБ"
            : CurrentSettings.GainDb != 0 ? $"{responseCaption} · прежний уровень {gain} дБ показан отдельно" : responseCaption;
        ResponseStatus.ToolTip = $"{ResponseStatus.Text}\nТочки задают усиление отдельных полос. Кривая показывает фильтры без компенсации запаса по перегрузке и без комнаты.";
    }

    private EqChannel[] ChannelsForPlot(EqBand[] bands)
    {
        if (SelectedChannel != EqChannel.All || liveChannels.Length == 0)
            return [SelectedChannel];
        bool commonCurveDrawn = false;
        var distinct = new List<EqChannel>();
        foreach (var channel in liveChannels)
        {
            if (bands.Any(band => band.Channel == channel && band.IsActive))
                distinct.Add(channel);
            else if (!commonCurveDrawn)
            {
                commonCurveDrawn = true;
                distinct.Add(channel);
            }
        }
        return distinct.ToArray();
    }

    private static string Legend(bool correction, EqChannel[] channels)
    {
        if (!correction && channels.Length == 1)
            return "Расчётная кривая EQ";
        string description = channels is [EqChannel.Left, EqChannel.Right] ? "Мятная · левый, жёлтая · правый"
            : channels.Length > 1 ? "Кривые по каналам" : "Мятная · итоговая коррекция";
        return correction ? description + " · серая · пользовательский EQ" : description;
    }

    private void EditorLoaded(object sender, RoutedEventArgs args)
    {
        owner = Window.GetWindow(this);
        if (owner is not null)
            owner.StateChanged += OwnerStateChanged;
        RefreshSpectrum();
    }

    private void EditorUnloaded(object sender, RoutedEventArgs args)
    {
        if (owner is not null)
            owner.StateChanged -= OwnerStateChanged;
        owner = null;
        audition.Stop();
        StopSpectrum();
    }

    private void OwnerStateChanged(object? sender, EventArgs args) => RefreshSpectrum();
    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => RefreshSpectrum();
    private void SpectrumToggled(object sender, RoutedEventArgs args) => RefreshSpectrum();

    private void RefreshSpectrum()
    {
        if (!ready)
            return;
        StopSpectrum();
        bool visible = SpectrumToggle.IsChecked == true && IsLoaded && IsVisible && owner?.WindowState != WindowState.Minimized;
        ResponsePlot.SetSpectrumVisible(visible);
        SpectrumStatus.Text = "";
        if (!visible)
            return;
        if (endpoint is null)
        {
            SpectrumStatus.Text = "Выход отключён";
            return;
        }
        spectrum = new EndpointSpectrum(endpoint.Id);
        lastSpectrumState = EndpointSpectrumState.Waiting;
        SpectrumStatus.Text = "Ожидание сигнала…";
        spectrumTicks.Start();
    }

    private void ReadSpectrum(object? sender, EventArgs args)
    {
        if (spectrum is null)
            return;
        var state = spectrum.Read(spectrumBins, out int sampleRate);
        if (state != lastSpectrumState)
        {
            SpectrumStatus.Text = state switch
            {
                EndpointSpectrumState.Available => "Спектр выхода",
                EndpointSpectrumState.Silence => "Тишина на выходе",
                EndpointSpectrumState.Unavailable => "Спектр недоступен",
                _ => "Ожидание сигнала…"
            };
            if (state != EndpointSpectrumState.Available)
                ResponsePlot.SetSpectrum([], sampleRate);
            lastSpectrumState = state;
        }
        if (state == EndpointSpectrumState.Available)
            ResponsePlot.SetSpectrum(spectrumBins, sampleRate);
        if (state == EndpointSpectrumState.Unavailable)
            StopSpectrum();
    }

    private void StopSpectrum()
    {
        spectrumTicks.Stop();
        spectrum?.Dispose();
        spectrum = null;
    }

}
