using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ProAtmos.Core;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Desktop;

internal sealed partial class StudioWindow
{
    private readonly HashSet<string> unsyncedVariants = new(StringComparer.Ordinal);
    private VariantStore? variants;
    private OutputVariants? displayedVariants;
    private string? displayedVariantLanguage;
    private string? variantError;
    private bool switchingVariant;
    private Task variantOperation = Task.CompletedTask;

    private void SetupVariants(string? path)
    {
        if (!prefsWritable) return;
        unsyncedVariants.UnionWith(saved.UnsyncedVariants ?? []);
        try
        {
            variants = new(path);
            foreach (var (id, settings) in profiles)
            {
                var tone = VariantTone.Capture(settings, headphones.GetValueOrDefault(id));
                if (variants.Get(id) is not { } list)
                    variants.Seed(id, tone);
                else if (unsyncedVariants.Contains(id))
                    variants.Set(id, list.Edit(tone));
            }
        }
        catch (Exception error)
        {
            variantError = error.Message;
            return;
        }
        SaveVariantButton.Click += (_, _) =>
        {
            if (output is { } target && variants.Get(target.Id) is { } list)
                StoreVariantChange(target.Id, list, list.Save());
        };
    }

    private void LoadOutputVariants(OutputDevice device)
    {
        if (variants is null) return;
        string id = device.Id;
        if (variants.Get(id) is not { } list)
            variants.Seed(id, VariantTone.Capture(profiles[id], headphones.GetValueOrDefault(id)));
        else
        {
            var tone = list.Selected.Current;
            if (!tone.Matches(VariantTone.Capture(profiles[id], headphones.GetValueOrDefault(id))))
            {
                profiles[id] = tone.ForOutput(profiles[id]);
                headphones[id] = tone.Headphones;
                drafts.Add(id);
            }
        }
        FlushVariants();
    }

    private void ObserveVariantAudio(string id)
    {
        if (variants?.Get(id) is not { } list) return;
        variants.Set(id, list.Edit(VariantTone.Capture(profiles[id], headphones.GetValueOrDefault(id))));
        unsyncedVariants.Add(id);
        FlushVariants();
        if (variantError is not null) preferencesDirty = true;
    }

    private void TrackVariantEdit(string id, Edit next)
    {
        unsyncedVariants.Add(id);
        if (variants?.Get(id) is { } list)
            variants.Set(id, list.Edit(VariantTone.Capture(next.Effects, next.Headphones)));
    }

    private void FlushVariants()
    {
        if (variants is null) return;
        try
        {
            variants.Flush();
            if (saved.UnsyncedVariants is not null) preferencesDirty = true;
            unsyncedVariants.Clear();
            variantError = null;
        }
        catch (Exception error) { variantError = error.Message; }
    }

    private void StoreVariantChange(string id, OutputVariants previous, OutputVariants next)
    {
        if (busy || closing || output?.Id != id || variants is null || variants.Get(id) != previous) return;
        variants.Set(id, next);
        FlushVariants();
        if (variantError is not null) variants.Set(id, previous);
        PaintState();
    }

    private async Task ChangeVariantAsync(string id, OutputVariants previous, OutputVariants next)
    {
        if (busy || closing || switchingVariant || output?.Id != id || variants is null ||
            variants.Get(id) != previous || previous == next) return;
        settling.Stop();
        SaveChangedPreferences();
        if (variantError is not null || persistenceError is not null)
        {
            PaintState();
            return;
        }
        switchingVariant = true;
        try
        {
            if (pendingEdits.Contains(id) && output.IsAvailable && status?.Applied is not null)
            {
                await ChangeProcessingAsync(false);
                if (closing || output?.Id != id || drafts.Contains(id)) return;
            }
            await ActivateVariantAsync(id, previous, next);
        }
        finally
        {
            switchingVariant = false;
            PaintEditor();
            PaintState();
        }
    }

    private async Task ActivateVariantAsync(string id, OutputVariants previous, OutputVariants next)
    {
        if (variants is null) return;
        var oldSettings = profiles[id];
        var oldHeadphones = headphones.GetValueOrDefault(id);
        bool oldDraft = drafts.Contains(id);
        var tone = next.Selected.Current;
        var edit = tone.ForOutput(oldSettings);
        var desired = AudioSettings(edit);
        var oldAudio = status?.Applied;
        bool attempted = false;
        bool stored = false;
        busy = true;
        ++statusVersion;
        notice = Text("Variant.Switching");
        PaintState();
        await operations.WaitAsync();
        try
        {
            await RestoreComparisonCoreAsync();
            if (oldAudio is not null)
            {
                status = await platform.GetStatusAsync(id, lifetime.Token);
                if (!status.Available || status.Applied is null || !SameSettings(status.Applied, oldAudio))
                    throw new InvalidOperationException(Text("Variant.OutputChanged"));
                if (!SameSettings(oldAudio, desired))
                {
                    attempted = true;
                    await ApplyVariantAudioAsync(id, desired);
                }
            }

            variants.Set(id, next);
            variants.Flush();
            stored = true;
            profiles[id] = edit;
            headphones[id] = tone.Headphones;
            if (oldAudio is null) drafts.Add(id);
            else drafts.Remove(id);
            preferencesDirty = true;
            SaveChangedPreferences();
            if (persistenceError is { } error) throw new IOException(error.Detail);
            history.Clear();
            selectedBand = 0;
            selectedChannel = EqChannel.All;
            ++revision;
            notice = null;
        }
        catch (Exception error)
        {
            variants.Set(id, previous);
            if (stored)
            {
                profiles[id] = oldSettings;
                headphones[id] = oldHeadphones;
                if (oldDraft) drafts.Add(id);
                else drafts.Remove(id);
                preferencesDirty = true;
                SaveChangedPreferences();
            }
            notice = Text("Variant.SwitchFailed", error.Message);
            if (attempted)
            {
                try { await ApplyVariantAudioAsync(id, oldAudio!); }
                catch (Exception rollback)
                {
                    drafts.Add(id);
                    preferencesDirty = true;
                    status = null;
                    notice = Text("Variant.RestoreFailed", rollback.Message);
                    refreshPending = true;
                }
            }
        }
        finally
        {
            operations.Release();
            FinishOperation();
        }
    }

    private async Task ApplyVariantAudioAsync(string id, DirectEffectSettings settings)
    {
        await platform.ApplyAsync(id, settings, lifetime.Token);
        status = await platform.GetStatusAsync(id, lifetime.Token);
        if (!status.Available || status.Applied is null || !SameSettings(status.Applied, settings))
            throw new InvalidOperationException(Text("Studio.Unconfirmed"));
    }

    private void PaintVariants()
    {
        var list = output is null ? null : variants?.Get(output.Id);
        bool hasDraft = list?.Selected.Draft is not null;
        VariantChoices.IsEnabled = list is not null && !busy && !closing && !switchingVariant &&
            (output?.IsAvailable != true || status is not null);
        SaveVariantButton.Content = Text("Variant.Save");
        SaveVariantButton.IsVisible = hasDraft;
        SaveVariantButton.IsEnabled = VariantChoices.IsEnabled;
        VariantState.IsVisible = hasDraft || variantError is not null;
        VariantState.Text = Text(variantError is null ? "Variant.Draft" :
            variants is null ? "Variant.ReadFailed" : "Variant.WriteFailed");
        ToolTip.SetTip(VariantState, variantError);
        if (displayedVariantLanguage == Language && SameVariantButtons(displayedVariants, list)) return;
        bool reveal = displayedVariants?.Active != list?.Active;
        bool focused = VariantChoices.IsKeyboardFocusWithin;
        displayedVariants = list;
        displayedVariantLanguage = Language;
        VariantChoices.Children.Clear();
        if (list is null || output is null) return;
        string id = output.Id;
        foreach (var item in list.Items)
        {
            bool active = item.Id == list.Active;
            string label = item.Title + (!active && item.Draft is not null ? " •" : "");
            var button = new Button
            {
                Tag = item.Id,
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 },
                Background = active ? Brush.Parse("#53E2CF") : Brushes.Transparent,
                Foreground = Brush.Parse(active ? "#081523" : "#D4E1EF"),
                Padding = new Thickness(12, 5),
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal
            };
            AutomationProperties.SetName(button, active ? Text("Variant.Selected", item.Title) : item.Title);
            ToolTip.SetTip(button, item.Title);
            button.Click += async (_, _) =>
            {
                if (variants?.Get(id) is not { } current || current.Active == item.Id) return;
                await (variantOperation = ChangeVariantAsync(id, current, current with { Active = item.Id }));
            };
            VariantChoices.Children.Add(button);
            if (active && (reveal || focused))
                Dispatcher.UIThread.Post(() =>
                {
                    if (button.Parent != VariantChoices || closing) return;
                    if (focused && button.IsEffectivelyEnabled) button.Focus();
                    button.BringIntoView();
                }, DispatcherPriority.Loaded);
        }

        var add = VariantTool("AddVariantButton", "Variant.Create", "M3 9 H15 M9 3 V15");
        add.Click += async (_, _) => await NameVariantAsync(id, false);
        VariantChoices.Children.Add(add);
        var menu = VariantTool("VariantMenuButton", "Variant.Manage", "M2 9 H3 M8 9 H9 M14 9 H15");
        var rename = new MenuItem { Header = Text("Variant.Rename") };
        var discard = new MenuItem { Header = Text("Variant.Discard"), Name = "RevertVariant", IsEnabled = hasDraft };
        var delete = new MenuItem { Header = Text("Variant.Delete"), IsEnabled = list.Items.Length > 1 };
        if (!delete.IsEnabled) ToolTip.SetTip(delete, Text("Variant.Last"));
        rename.Click += async (_, _) => await NameVariantAsync(id, true);
        discard.Click += async (_, _) => await ConfirmVariantChangeAsync(id, false);
        delete.Click += async (_, _) => await ConfirmVariantChangeAsync(id, true);
        menu.Flyout = new MenuFlyout { Items = { rename, discard, delete } };
        VariantChoices.Children.Add(menu);
    }

    private static bool SameVariantButtons(OutputVariants? left, OutputVariants? right) =>
        ReferenceEquals(left, right) || left is not null && right is not null &&
        left.Active == right.Active && left.Items.Length == right.Items.Length &&
        left.Items.Zip(right.Items).All(pair => pair.First.Id == pair.Second.Id &&
            pair.First.Name == pair.Second.Name && (pair.First.Draft is null) == (pair.Second.Draft is null));

    private static Button VariantTool(string name, string label, string path)
    {
        var button = new Button
        {
            Name = name,
            Width = 32,
            Padding = new Thickness(5),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = Brushes.Transparent,
            Content = new Avalonia.Controls.Shapes.Path
            {
                Width = 18, Height = 18, Data = Geometry.Parse(path), Stroke = Brush.Parse("#D4E1EF"),
                StrokeThickness = 2, StrokeLineCap = PenLineCap.Round
            }
        };
        AutomationProperties.SetName(button, Text(label));
        ToolTip.SetTip(button, Text(label));
        return button;
    }

    private async Task ConfirmVariantChangeAsync(string id, bool delete)
    {
        if (variants?.Get(id) is not { } list || busy || output?.Id != id ||
            (delete ? list.Items.Length < 2 : list.Selected.Draft is null)) return;
        string action = Text(delete ? "Variant.Delete" : "Variant.Discard");
        var next = delete ? list.Delete() : list.Discard();
        string prompt = delete ? Text("Variant.DeleteQuestion", list.Selected.Title, next.Selected.Title)
            : Text("Variant.DiscardQuestion", list.Selected.Title);
        if (await ConfirmAsync(action, prompt, action))
            await (variantOperation = ChangeVariantAsync(id, list, next));
    }

    private async Task NameVariantAsync(string id, bool rename)
    {
        if (variants?.Get(id) is not { } list || busy || output?.Id != id) return;
        string label = Text(rename ? "Variant.Rename" : "Variant.Create");
        var dialog = new Window
        {
            Title = label, Width = 400, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var name = new TextBox
        {
            Name = "VariantName", MaxLength = OutputVariants.NameLength,
            Text = rename ? list.Selected.Title : Text("Variant.Number", list.Items.Length + 1)
        };
        AutomationProperties.SetName(name, Text("Variant.Name"));
        var copy = new CheckBox { Content = Text("Variant.Copy"), IsVisible = !rename, IsChecked = true };
        var invalid = new TextBlock { Text = Text("Variant.BadName"), TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#FFD182") };
        var cancel = new Button { Content = Text("Editor.Cancel"), IsCancel = true };
        var accept = new Button { Name = "ConfirmVariantName", Content = label, IsDefault = true };
        void Validate()
        {
            accept.IsEnabled = list.Accepts(name.Text ?? "", rename);
            invalid.IsVisible = !accept.IsEnabled;
        }
        name.TextChanged += (_, _) => Validate();
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = Text("Variant.Name") }, name, invalid, copy,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancel, accept }
                }
            }
        };
        Validate();
        dialog.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        if (!await dialog.ShowDialog<bool>(this) || !list.Accepts(name.Text ?? "", rename)) return;
        if (rename) StoreVariantChange(id, list, list.Rename(name.Text!));
        else await (variantOperation = ChangeVariantAsync(id, list, list.Add(name.Text!, copy.IsChecked == true)));
    }
}
