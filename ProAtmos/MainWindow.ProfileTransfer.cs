using System.IO;
using System.Windows;
using Microsoft.Win32;
using ProAtmos.Audio;
using ProAtmos.Direct;

namespace ProAtmos;

public partial class MainWindow
{
    private sealed record TransferState(DirectEffectSettings Effects, bool HadHeadphones, HeadphoneProfile? Headphones);
    private readonly Dictionary<string, TransferState> transferUndo = new(StringComparer.Ordinal);
    private const string TransferFilter = "Профили Pro-Atmos (*.proatmos.json)|*.proatmos.json|JSON (*.json)|*.json";

    private bool CanUndoImportedProfile => Output is { } output && transferUndo.ContainsKey(output.Id);

    private void ForgetProfileTransferUndo(string id) => transferUndo.Remove(id);

    private void ExportSettingsFile(object sender, RoutedEventArgs args)
    {
        if (Output is not { } output)
            return;
        Equalizer.Flush();
        if (!profiles.TryGetValue(output.Id, out var settings))
            return;
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт профиля выхода",
            Filter = TransferFilter,
            DefaultExt = PortableOutputProfile.Extension,
            FileName = "Pro-Atmos" + PortableOutputProfile.Extension,
            AddExtension = true
        };
        modalSettingsOpen = true;
        try
        {
            if (dialog.ShowDialog(this) != true)
                return;
            var headphones = headphoneProfiles.GetValueOrDefault(output.Id);
            if (settings.HeadphoneCorrection is not null && headphones?.Correction is null)
                throw new InvalidDataException("Откройте и сохраните профиль наушников перед экспортом его коррекции.");
            PortableOutputProfile.Create(settings, headphones).Write(dialog.FileName);
            StatusLine.Text = $"Профиль для «{output.Name}» экспортирован.";
        }
        catch (Exception error) when (IsTransferError(error))
        {
            ShowTransferError("Не удалось экспортировать профиль", error);
        }
        finally { modalSettingsOpen = false; }
    }

    private void ImportSettingsFile(object sender, RoutedEventArgs args)
    {
        if (Output is not { } output)
            return;
        Equalizer.Flush();
        if (!profiles.TryGetValue(output.Id, out var settings))
            return;
        var dialog = new OpenFileDialog
        {
            Title = "Импорт профиля выхода",
            Filter = TransferFilter,
            CheckFileExists = true
        };
        modalSettingsOpen = true;
        try
        {
            if (dialog.ShowDialog(this) != true)
                return;
            var profile = PortableOutputProfile.Read(dialog.FileName);
            var effects = profile.Effects;
            var hasCorrection = profile.Headphones?.Correction is not null;
            if (!HasStereoHeadphones(output) && (effects.Spatial || effects.Crossfeed || hasCorrection))
                throw new InvalidDataException("В файле есть обработка для стереонаушников. Выберите стереовыход для наушников в разделе «Устройство».");
            string room = effects.Spatial ? (effects.RoomStyle == RoomStyle.Wide ? "широкая комната" : "естественная комната")
                : effects.Crossfeed ? "Crossfeed" : "выкл.";
            string headphones = profile.Headphones?.Model ?? "без профиля";
            string description = $"Выход «{output.Name}»\n\nРучных фильтров: {effects.GetBands().Count(band => band.IsActive)}\n" +
                $"Усиление: {effects.GainDb:+0.##;−0.##;0} дБ\nПространство: {room}\nНаушники: {headphones}";
            if (hasCorrection)
                description += " · с коррекцией";
            if (effects.GainDb > 0)
                description += "\n\nПоложительное усиление может перегрузить цифровые пики.";
            if (MessageBox.Show(this, description, "Заменить настройки выбранного выхода?",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return;
            if (Output?.Id != output.Id)
                throw new InvalidOperationException("Выбранный выход изменился. Откройте импорт снова.");
            var before = new TransferState(settings,
                headphoneProfiles.TryGetValue(output.Id, out var previous), previous);
            if (!ReplaceTransferredSettings(output, new(effects, true, profile.Headphones)))
                return;
            transferUndo[output.Id] = before;
            profileUndo.Remove(output.Id);
            ShowSecondary(null);
            UpdateUndo();
            StatusLine.Text = activeSettings is null || !effectReady || outdated
                ? "Профиль импортирован. Для звука включите обработку. Ctrl+Z отменяет импорт."
                : "Профиль импортирован. Ctrl+Z отменяет импорт.";
        }
        catch (Exception error) when (IsTransferError(error))
        {
            ShowTransferError("Не удалось импортировать профиль", error);
        }
        finally { modalSettingsOpen = false; }
    }

    private bool TryUndoImportedProfile()
    {
        if (Output is not { } output || !transferUndo.TryGetValue(output.Id, out var before))
            return false;
        if (ReplaceTransferredSettings(output, before))
        {
            transferUndo.Remove(output.Id);
            UpdateUndo();
            StatusLine.Text = "Восстановлены настройки до импорта.";
        }
        return true;
    }

    private bool ReplaceTransferredSettings(AudioEndpoint output, TransferState next)
    {
        string id = output.Id;
        var previousEffects = profiles[id];
        bool hadHeadphones = headphoneProfiles.TryGetValue(id, out var previousHeadphones);
        SetTransferHeadphones(id, next.HadHeadphones, next.Headphones);
        var effects = WithHeadphoneCorrection(output, next.Effects);
        profiles[id] = effects;
        try { SavePreferences(); }
        catch (Exception error) when (IsTransferError(error))
        {
            SetTransferHeadphones(id, hadHeadphones, previousHeadphones);
            profiles[id] = previousEffects;
            ShowTransferError("Не удалось сохранить настройки выхода", error);
            return false;
        }
        FinishComparison(output);
        ShowEffectSettings(output, effects, preserveHistory: false);
        QueueEdit(output, effects, immediate: true);
        return true;
    }

    private void SetTransferHeadphones(string id, bool hadProfile, HeadphoneProfile? headphones)
    {
        if (hadProfile)
            headphoneProfiles[id] = headphones;
        else
            headphoneProfiles.Remove(id);
    }

    private static bool IsTransferError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException;

    private void ShowTransferError(string title, Exception error)
    {
        StatusLine.Text = $"{title}. {error.Message}";
        MessageBox.Show(this, error.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
