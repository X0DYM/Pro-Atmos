using Avalonia;
using Avalonia.Controls;
using Polyline = Avalonia.Controls.Shapes.Polyline;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ProAtmos.Desktop;
using ProAtmos.Direct;
using ProAtmos.Localization;

internal static class HeadphoneDialogChecks
{
    internal static void Run(string[] args)
    {
        var owner = new Window();
        owner.Show();
        try
        {
            CheckVariantSelection(owner);
            CheckApproximation(owner);
            CheckExistingCorrection(owner);
            CheckInactiveCorrection(owner);
            CheckUnavailableApproximation(owner);
            CheckCompactLocalized(owner, args);
        }
        finally { owner.Close(); }
        Console.WriteLine("PASS headphone variant selection, approximation, inactive EQ, preview, A/B, save and legacy strength.");
    }

    private static void CheckVariantSelection(Window owner)
    {
        var result = HeadphoneDialog.EditAsync(owner, null, 48000, 0, null);
        var dialog = OpenDialog(owner);
        var products = Get<ListBox>(dialog, "Products");
        var search = Get<TextBox>(dialog, "SearchBox");
        search.Focus();
        search.Text = "Logitech G PRO X 2 LIGHTSPEED";
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        Wait(() => products.Items.Any(item => item?.ToString()?.Contains("PRO X 2 LIGHTSPEED", StringComparison.OrdinalIgnoreCase) == true));
        products.SelectedItem = products.Items.First(item => item?.ToString()?.Contains("PRO X 2 LIGHTSPEED", StringComparison.OrdinalIgnoreCase) == true);
        var presets = Get<ComboBox>(dialog, "Presets");
        var use = Get<CheckBox>(dialog, "UsePreset");
        Require(presets.ItemCount >= 2 && presets.SelectedIndex == -1 && use.IsChecked != true,
            "A model with several measured variants needs an explicit preset choice.");
        presets.SelectedIndex = 0;
        Require(use.IsChecked == true && Get<Slider>(dialog, "Strength").Value == 50,
            "A new explicitly selected standard preset starts at 50%.");
        Click(dialog, "Cancel");
        Wait(() => result.IsCompleted);
        Require(result.Result is null, "Cancelling leaves no profile change.");
    }

    private static void CheckApproximation(Window owner)
    {
        var model = MakeProfile(HeadphonePads.Unknown, null);
        var calls = new List<(HeadphoneCorrection? Correction, double Bass, bool? Before)>();
        var result = HeadphoneDialog.EditAsync(owner, model, 96000, 0, (correction, bass, before) =>
        {
            calls.Add((correction, bass, before));
            return Task.CompletedTask;
        });
        var dialog = OpenDialog(owner);
        var presets = Get<ComboBox>(dialog, "Presets");
        Require(presets.ItemCount == 0, "Stock correction must stay hidden for unknown pads.");
        Get<CheckBox>(dialog, "TrySimilar").IsChecked = true;
        Require(presets.ItemCount == 1 && presets.SelectedIndex == -1,
            "An approximate preset must use the same physical slider positions and be chosen explicitly.");
        presets.SelectedIndex = 0;
        Require(!Get<Button>(dialog, "Save").IsEnabled && Get<Slider>(dialog, "Strength").Value == 25,
            "A new approximate match starts at 25% and waits for A/B.");
        Get<Slider>(dialog, "Bass").Value = 2;
        Click(dialog, "ListenBefore");
        Require(!Get<Button>(dialog, "Save").IsEnabled, "Hearing only one variant cannot complete the comparison.");
        Click(dialog, "ListenAfter");
        Require(Get<Button>(dialog, "Save").IsEnabled && calls.Count == 2 &&
            calls[0] is ({ ApproximateMatch: true, StrengthPercent: 25 }, 2, true) &&
            calls[1] is ({ ApproximateMatch: true, StrengthPercent: 25 }, 2, false),
            "Both level-matched variants use the same proposed profile and bass.");
        Get<Slider>(dialog, "Strength").Value = 32;
        Require(calls.Last().Before is null && !Get<Button>(dialog, "Save").IsEnabled,
            "Changing a candidate restores the baseline and invalidates the comparison.");
        Click(dialog, "ListenBefore");
        Click(dialog, "ListenAfter");
        Click(dialog, "Save");
        Wait(() => result.IsCompleted);
        Require(result.Result is { BassDb: 2, Profile.Pads: HeadphonePads.Unknown,
                Profile.Correction: { ApproximateMatch: true, StrengthPercent: 32 } },
            "Saving preserves both the unknown physical pad type and the deliberate approximation.");
    }

    private static void CheckExistingCorrection(Window owner)
    {
        var original = MakeProfile(HeadphonePads.Stock, HeadphonePresets.OfflinePresets()[4]);
        var result = HeadphoneDialog.EditAsync(owner, original, 48000, -1.5, null);
        var dialog = OpenDialog(owner);
        Require(Get<CheckBox>(dialog, "UsePreset").IsChecked == true && Get<Slider>(dialog, "Strength").Value == 100 &&
            Get<Slider>(dialog, "Bass").Value == -1.5, "An existing preset keeps its original strength and bass value.");
        Click(dialog, "Cancel");
        Wait(() => result.IsCompleted);
    }

    private static void CheckInactiveCorrection(Window owner)
    {
        var correction = HeadphonePresets.OfflinePresets()[4] with { StrengthPercent = 30 };
        var profile = MakeProfile(HeadphonePads.Stock, correction);
        var calls = new List<(HeadphoneCorrection? Correction, double Bass, bool? Before)>();
        Task Listen(HeadphoneCorrection? next, double bass, bool? before)
        {
            calls.Add((next, bass, before));
            return Task.CompletedTask;
        }

        var result = HeadphoneDialog.EditAsync(owner, profile, 96000, 2, Listen);
        var dialog = OpenDialog(owner);
        var preview = Get<Canvas>(dialog, "Preview");
        var use = Get<CheckBox>(dialog, "UsePreset");
        dialog.UpdateLayout();
        Require(preview.Children.OfType<Polyline>().Count() == 3, "Measured model shows source, estimate and correction.");
        use.IsChecked = false;
        dialog.UpdateLayout();
        var bassCurve = preview.Children.OfType<Polyline>().ToArray();
        Require(bassCurve.Length == 1 && bassCurve[0].Points[0].Y < bassCurve[0].Points[^1].Y &&
            !Get<Button>(dialog, "MeasurementSource").IsVisible, "With correction off, the curve shows only the active bass shelf.");
        Click(dialog, "ListenAfter");
        Require(calls.Single() is (null, 2, false), "The audition must match the bass-only graph.");
        Click(dialog, "Save");
        Wait(() => result.IsCompleted);
        Require(result.Result is { BassDb: 2, Profile.Correction: null, Profile.RememberedCorrection.StrengthPercent: 30 },
            "The disabled correction keeps its preset and strength without applying it.");

        result = HeadphoneDialog.EditAsync(owner, result.Result!.Profile, 96000, 2, Listen);
        dialog = OpenDialog(owner);
        use = Get<CheckBox>(dialog, "UsePreset");
        var strength = Get<Slider>(dialog, "Strength");
        Require(use.IsChecked == false && strength.Value == 30, "Reopening keeps the stored preset off.");
        use.IsChecked = true;
        strength.Value = 0;
        Get<Slider>(dialog, "Bass").Value = 0;
        Require(!Get<Button>(dialog, "ListenBefore").IsEnabled && !Get<Button>(dialog, "ListenAfter").IsEnabled &&
            !Get<Canvas>(dialog, "Preview").IsVisible, "With neither bass nor active correction, the two sides are identical.");
        Click(dialog, "Save");
        Wait(() => result.IsCompleted);
        Require(result.Result is { BassDb: 0, Profile.Correction.StrengthPercent: 0, Profile.RememberedCorrection: null },
            "An explicit zero remains adjustable, distinct from an unchecked preset.");
    }

    private static void CheckUnavailableApproximation(Window owner)
    {
        var profile = MakeProfile(HeadphonePads.Unknown, null);
        var result = HeadphoneDialog.EditAsync(owner, profile, 96000, 0, null);
        var dialog = OpenDialog(owner);
        Get<CheckBox>(dialog, "TrySimilar").IsChecked = true;
        Get<ComboBox>(dialog, "Presets").SelectedIndex = 0;
        Require(Get<Button>(dialog, "Save").IsEnabled && Get<CheckBox>(dialog, "UsePreset").IsChecked == false &&
            !Get<CheckBox>(dialog, "UsePreset").IsEnabled, "An unavailable comparison still allows storing an inactive model.");
        Click(dialog, "Save");
        Wait(() => result.IsCompleted);
        Require(result.Result?.Profile is { Correction: null, RememberedCorrection: { ApproximateMatch: true, StrengthPercent: 25 } },
            "Unverified approximation must remain disabled.");
        result = HeadphoneDialog.EditAsync(owner, result.Result!.Profile, 96000, 0, (_, _, _) => Task.CompletedTask);
        dialog = OpenDialog(owner);
        var use = Get<CheckBox>(dialog, "UsePreset");
        Require(use.IsChecked == false && use.IsEnabled, "Reopening on a connected output does not silently enable approximation.");
        use.IsChecked = true;
        Require(!Get<Button>(dialog, "Save").IsEnabled, "A remembered approximate preset still needs a fresh A/B.");
        Click(dialog, "Cancel");
        Wait(() => result.IsCompleted);
    }

    private static void CheckCompactLocalized(Window owner, string[] args)
    {
        string originalLanguage = UiLanguage.Language;
        try
        {
            foreach (string language in new[] { "ru-RU", "en-US", "zh-Hans" })
            {
                UiLanguage.Set(language);
                var profile = MakeProfile(HeadphonePads.Stock, HeadphonePresets.OfflinePresets()[4]);
                var result = HeadphoneDialog.EditAsync(owner, profile, 96000, 1, (_, _, _) => Task.CompletedTask);
                var dialog = OpenDialog(owner);
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                dialog.UpdateLayout();
                var before = Get<Button>(dialog, "ListenBefore");
                var after = Get<Button>(dialog, "ListenAfter");
                var save = Get<Button>(dialog, "Save");
                var left = Get<ComboBox>(dialog, "LeftPosition");
                var right = Get<ComboBox>(dialog, "RightPosition");
                foreach (var box in new[] { left, right })
                {
                    var text = new TextBlock { FontFamily = box.FontFamily, FontSize = box.FontSize };
                    foreach (var label in box.Items.Cast<string>())
                    {
                        text.Text = label;
                        text.Measure(Size.Infinity);
                        Require(box.Bounds.Width >= text.DesiredSize.Width + 48,
                            $"The complete {language} label '{label}' must fit the earcup selector.");
                    }
                    var p = box.TranslatePoint(default, dialog);
                    var start = before.TranslatePoint(default, dialog);
                    Require(p.HasValue && start.HasValue && p.Value.Y + box.Bounds.Height <= start.Value.Y,
                        "Earcup selectors stay above the pinned comparison row at minimum size.");
                }
                Require(dialog.Title == UiLanguage.Text("Phones.Title") &&
                    Equals(before.Content, UiLanguage.Text("Phones.Before")) &&
                    Equals(after.Content, UiLanguage.Text("Phones.After")) &&
                    Equals(save.Content, UiLanguage.Text("Phones.Save")), "Headphone dialog actions display the chosen language.");
                foreach (var control in new[] { before, after, save })
                {
                    var position = control.TranslatePoint(default, dialog);
                    Require(position is { } p && p.X >= 0 && p.Y >= 0 &&
                        p.X + control.Bounds.Width <= dialog.Bounds.Width && p.Y + control.Bounds.Height <= dialog.Bounds.Height,
                        "Comparison and save actions fit the minimum headphone window.");
                }
                if (args.Length != 0)
                {
                    using var bitmap = dialog.CaptureRenderedFrame() ?? throw new InvalidOperationException("No headphone dialog rendered.");
                    Directory.CreateDirectory(args[0]);
                    bitmap.Save(Path.Combine(args[0], $"headphones-compact-{language}.png"), new PngBitmapEncoderOptions());
                    dialog.Width = 940;
                    dialog.Height = 660;
                    dialog.UpdateLayout();
                    using var expanded = dialog.CaptureRenderedFrame() ?? throw new InvalidOperationException("No headphone dialog rendered.");
                    expanded.Save(Path.Combine(args[0], $"headphones-default-{language}.png"), new PngBitmapEncoderOptions());
                }
                Click(dialog, "Cancel");
                Wait(() => result.IsCompleted);
            }
        }
        finally { UiLanguage.Set(originalLanguage); }
    }

    private static HeadphoneProfile MakeProfile(HeadphonePads pads, HeadphoneCorrection? correction) =>
        new(HeadphonePresets.DemoModel, 16, null, HeadphoneDriverType.Dynamic, pads, 4, 4,
            correction, HeadphonePresets.DemoProductId, correction?.Id);

    private static HeadphoneDialog OpenDialog(Window owner)
    {
        var dialog = owner.OwnedWindows.OfType<HeadphoneDialog>().Single();
        Wait(() => Get<ComboBox>(dialog, "BrandBox").ItemCount > 1);
        return dialog;
    }

    private static T Get<T>(Control parent, string name) where T : Control =>
        parent.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private static void Click(HeadphoneDialog dialog, string name) =>
        Get<Button>(dialog, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Wait(Func<bool> condition)
    {
        long deadline = Environment.TickCount64 + 5000;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Require(condition(), "The headphone dialog test did not reach the expected state.");
    }
}
