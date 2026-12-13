using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProAtmos;
using ProAtmos.Core;
using ProAtmos.Desktop;
using ProAtmos.Direct;
using ProAtmos.Localization;

internal static class VariantUiChecks
{
    private const string Output = "fixture-variant-dac";

    internal static void Run(string path)
    {
        var baseline = new DirectEffectSettings(Spatial: true, DepthPercent: 32, GainDb: -2);
        var stored = JsonSerializer.Serialize(new Preferences(Output: Output, EffectProfiles: new() { [Output] = baseline }));
        var fixture = new Fixture(baseline);
        bool rejectSave = false;
        var window = Open();
        Button[] Choices() => Get<StackPanel>(window, "VariantChoices").Children.OfType<Button>()
            .Where(item => item.Tag is Guid).ToArray();
        bool Draft() => Get<TextBlock>(window, "VariantState") is { IsVisible: true } label &&
            label.Text == UiLanguage.Text("Variant.Draft");
        bool Ready() => Get<StackPanel>(window, "VariantChoices").IsEffectivelyEnabled;
        double Depth() => Get<Slider>(window, "DepthSlider").Value;

        StudioWindow Open()
        {
            var studio = new StudioWindow(fixture, JsonSerializer.Deserialize<Preferences>(stored)!,
                state =>
                {
                    if (rejectSave)
                    {
                        rejectSave = false;
                        throw new IOException("Failed compatibility write.");
                    }
                    stored = JsonSerializer.Serialize(state);
                }, path);
            studio.Show();
            Checks.Wait(() => Get<StackPanel>(studio, "VariantChoices").IsEffectivelyEnabled &&
                Get<StackPanel>(studio, "VariantChoices").Children.OfType<Button>().Any(b => b.Tag is Guid),
                "variant selector loaded");
            return studio;
        }

        Require(Choices().Length == 1 && Depth() == 32 && fixture.Writes.Count == 0 && !File.Exists(path),
            "Migrating the main variant must not change processing.");
        var main = Choices()[0].Tag;
        Click(Get<Button>(window, "AddVariantButton"));
        Checks.Wait(() => window.OwnedWindows.Any(), "new variant name dialog");
        var dialog = window.OwnedWindows.Single();
        Get<TextBox>(dialog, "VariantName").Text = "Evening";
        Click(Get<Button>(dialog, "ConfirmVariantName"));
        Checks.Wait(() => Choices().Length == 2 && Ready() && !window.OwnedWindows.Contains(dialog), "new variant");
        var copy = Choices().Single(item => !Equals(main, item.Tag)).Tag;

        Get<Slider>(window, "DepthSlider").Value = 72;
        Get<Slider>(window, "OutputGain").Value = -5;
        Checks.Wait(() => fixture.Applied is { DepthPercent: 72, GainDb: -5, UsePostProcessingGain: true } &&
            Ready() && Draft(), "audible variant draft");
        Click(Get<Button>(window, "SaveVariantButton"));
        Checks.Wait(() => !Draft() && Ready(), "explicit save");
        Get<Slider>(window, "DepthSlider").Value = 81;
        Checks.Wait(() => fixture.Applied.DepthPercent == 81 && Draft() && Ready(), "independent unsaved change");

        Click(Choices().Single(item => Equals(main, item.Tag)));
        Checks.Wait(() => fixture.Applied.DepthPercent == 32 && Depth() == 32 && Ready(), "switch back to main variant");
        Require(!Draft() && fixture.Applied is { GainDb: -5, UsePostProcessingGain: true },
            "A variant must not roll back either output gain or gain staging.");
        Click(Choices().Single(item => Equals(copy, item.Tag)));
        Checks.Wait(() => fixture.Applied.DepthPercent == 81 && Depth() == 81 && Draft() && Ready(), "restore draft");

        var start = fixture.Writes.Count;
        fixture.ThrowAfterWrite = true;
        Click(Choices().Single(item => Equals(main, item.Tag)));
        Checks.Wait(() => fixture.Writes.Count >= start + 2 && Ready(), "rollback after an applied write failed");
        Require(fixture.Writes[start].DepthPercent == 32 && fixture.Applied.DepthPercent == 81 && Depth() == 81 && Draft(),
            "Rollback must restore both the active audio and the editor draft.");
        start = fixture.Writes.Count;
        fixture.MismatchAfterWrite = true;
        Click(Choices().Single(item => Equals(main, item.Tag)));
        Checks.Wait(() => fixture.Writes.Count >= start + 2 && Ready(), "rollback after an unconfirmed readback");
        Require(fixture.Applied.DepthPercent == 81 && Depth() == 81 && Draft(),
            "Status mismatch must restore the previous tone.");
        start = fixture.Writes.Count;
        rejectSave = true;
        Click(Choices().Single(item => Equals(main, item.Tag)));
        Checks.Wait(() => fixture.Writes.Count >= start + 2 && Ready(), "rollback after a preferences save failure");
        Require(fixture.Applied.DepthPercent == 81 && Depth() == 81 && Draft() &&
            new VariantStore(path).Get(Output)?.Active == (Guid)copy!,
            "A failed compatibility write must restore the previous variant on disk and in the editor.");
        window.Close();
        Checks.Wait(() => fixture.Disposed, "close after a failed switch");

        fixture = new Fixture(fixture.Applied);
        window = Open();
        Require(Choices().Length == 2 && Choices().Any(item => Equals(copy, item.Tag)) && Draft() && Depth() == 81 &&
            Get<Slider>(window, "OutputGain").Value == -5 && fixture.Writes.Count == 0,
            "Reopening must preserve the draft and output gain without reapplying processing.");
        var menu = (MenuFlyout)Get<Button>(window, "VariantMenuButton").Flyout!;
        var revert = menu.Items.OfType<MenuItem>().Single(item => item.Name == "RevertVariant");
        Require(revert.IsEnabled, "An unsaved draft must be revertible.");
        revert.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Checks.Wait(() => window.OwnedWindows.Any(), "confirm discarding variant edits");
        var confirm = window.OwnedWindows.Single();
        Click(confirm.GetVisualDescendants().OfType<Button>().Single(button =>
            Equals(button.Content, UiLanguage.Text("Variant.Discard"))));
        Checks.Wait(() => fixture.Applied.DepthPercent == 72 && Depth() == 72 && Ready() && !Draft(),
            "restore explicitly saved version after restart");
        Require(fixture.Applied.GainDb == -5, "Discarding a variant draft must preserve the output gain.");
        Click(Get<Button>(window, "ProcessButton"));
        Checks.Wait(() => !fixture.Enabled && Ready(), "disable processing");
        start = fixture.Writes.Count;
        Click(Choices().Single(item => Equals(main, item.Tag)));
        Checks.Wait(() => Depth() == 32 && Ready(), "switch while disabled");
        Require(!fixture.Enabled && fixture.Writes.Count == start,
            "Choosing a variant must not enable an inactive effect.");
        File.Move(path, path + ".original");
        Directory.CreateDirectory(path);
        try
        {
            Get<Slider>(window, "DepthSlider").Value = 58;
            window.Close();
            Checks.Wait(() => fixture.Disposed, "close with a blocked variant archive");
        }
        finally
        {
            Directory.Delete(path);
            File.Move(path + ".original", path);
        }
        fixture = new Fixture(fixture.Applied);
        window = Open();
        Require(Draft() && Depth() == 58 && fixture.Writes.Count == 0,
            "An older archive must not erase the latest draft after its write failed.");
        window.Close();
        Checks.Wait(() => fixture.Disposed, "close reopened variant window");
        Require(new VariantStore(path).Get(Output)?.Selected is { Saved.Effects.DepthPercent: 32, Draft.Effects.DepthPercent: 58 },
            "The original saved variant and its recovered draft must survive a restart.");
        Console.WriteLine("PASS variant migration, draft switching, shared gain, write rollback and reopening.");
    }

    private static T Get<T>(Window window, string name) where T : Control =>
        window is StudioWindow && window.FindControl<T>(name) is { } existing ? existing :
            window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Click(Button button)
    {
        Require(button.IsEffectivelyEnabled && button.IsEffectivelyVisible, $"Unavailable variant action {button.Name}.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Require(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }

    private sealed class Fixture(DirectEffectSettings initial) : IAudioPlatform
    {
        public event Action? OutputsChanged { add { } remove { } }
        public List<DirectEffectSettings> Writes { get; } = [];
        public DirectEffectSettings Applied { get; private set; } = initial;
        public bool ThrowAfterWrite { get; set; }
        public bool MismatchAfterWrite { get; set; }
        public bool Enabled { get; private set; } = true;
        private bool mismatched;
        public bool Disposed { get; private set; }

        public Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default) =>
            Task.FromResult<IReadOnlyList<OutputDevice>>([new(Output, "Fixture DAC", 96000, 2, 3, true)]);

        public Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default)
        {
            var read = mismatched ? Applied with { DepthPercent = 99 } : Applied;
            mismatched = false;
            return Task.FromResult(new EffectStatus(outputId == Output, Enabled ? read : null, "Fixture")
                { Connection = Enabled ? EffectConnection.Configured : EffectConnection.Disabled });
        }

        public Task ApplyAsync(string outputId, DirectEffectSettings? settings, CancellationToken cancellation = default)
        {
            Require(outputId == Output, "Switching must preserve the endpoint.");
            Enabled = settings is not null;
            if (settings is null) return Task.CompletedTask;
            mismatched = MismatchAfterWrite;
            MismatchAfterWrite = false;
            Applied = settings;
            Writes.Add(Applied);
            if (!ThrowAfterWrite) return Task.CompletedTask;
            ThrowAfterWrite = false;
            return Task.FromException(new IOException("Simulated failure after writing the new audio settings."));
        }

        public void Dispose() => Disposed = true;
    }
}
