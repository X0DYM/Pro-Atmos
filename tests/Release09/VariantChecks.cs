using System.Text.Json;
using ProAtmos.Desktop;
using ProAtmos.Direct;

internal static class VariantChecks
{
    internal static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("proatmos-variants-");
        string archive = Path.Combine(folder.FullName, "variants.json");
        string studio = Path.Combine(folder.FullName, "studio-variants.json");
        try
        {
            CheckStore(archive);
            VariantUiChecks.Run(studio);
        }
        finally
        {
            File.Delete(archive);
            File.Delete(studio);
            folder.Delete();
        }
    }

    private static void CheckStore(string path)
    {
        var store = new VariantStore(path);
        var phones = new HeadphoneProfile("Studio", 80, 44, HeadphoneDriverType.Dynamic, HeadphonePads.Stock,
            null, null, null);
        var effects = new DirectEffectSettings(Spatial: false, GainDb: -3, Crossfeed: true,
            Bands: [new(EqBandType.Peak, 530, -3, 1, EqChannel.Right)], UsePostProcessingGain: true, HeadphoneBassDb: 2);
        var primary = OutputVariants.Initial(VariantTone.Capture(effects, phones));
        var empty = primary.Add("Quiet", false);
        Require(empty.Selected is { Draft: null, Saved.Headphones: null, Saved.Effects.Spatial: false } &&
            empty.Selected.Saved.ForOutput(effects) is { GainDb: -3, UsePostProcessingGain: true, HeadphoneBassDb: 0 },
            "A new empty variant carries only the output gain.");
        var copy = primary.Add("Quiet", true);
        Require(copy.Selected.Saved.Effects.Crossfeed && copy.Selected.Saved.Headphones == phones &&
            !copy.Accepts(" quiet ", false) && !copy.Accepts("", true), "Copy and unique names.");
        var changed = copy.Edit(VariantTone.Capture(effects with { HeadphoneBassDb = 1.5 }, phones with { Model = "Bass" }));
        Require(changed.Selected.Draft is not null && changed.Selected.Saved.Headphones?.Model == "Studio" &&
            changed.Save().Selected.Saved.Headphones?.Model == "Bass" &&
            changed.Discard().Selected.Current.Effects.HeadphoneBassDb == 2, "Draft changes never replace a saved model.");
        store.Set("dac", changed.Rename("Evening"));
        store.Set("second", primary);
        store.Flush();
        var reopened = new VariantStore(path);
        var current = reopened.Get("dac")!;
        Require(current.Selected.Title == "Evening" && current.Selected.Current.Headphones?.Model == "Bass" &&
            current.Selected.Current.Effects.Bands![0].Channel == EqChannel.Right &&
            current.Selected.Saved.ForOutput(effects with { GainDb = -5 }) is { GainDb: -5, UsePostProcessingGain: true } &&
            reopened.Get("second")!.Selected.Draft is null, "Reopen preserves per-output settings.");
        Require(current.Delete().Selected.Id == primary.Active &&
            current.Edit(VariantTone.Capture(effects, phones)).Selected.Draft is null, "Delete or return to saved values.");
        var prior = File.ReadAllBytes(path);
        reopened.Set("dac", current with { Active = Guid.NewGuid() });
        try
        {
            reopened.Flush();
            throw new InvalidOperationException("Invalid variants replaced a valid archive.");
        }
        catch (InvalidDataException) { }
        Require(File.ReadAllBytes(path).SequenceEqual(prior), "Rejected write must preserve the previous archive.");
        File.WriteAllText(path, """{"Version":2,"Outputs":{}}""");
        try
        {
            _ = new VariantStore(path);
            throw new InvalidOperationException("Unknown schema accepted.");
        }
        catch (InvalidDataException) { }
        File.WriteAllText(path, """{"Version":1,"Outputs":{},"Outputs":{}}""");
        try
        {
            _ = new VariantStore(path);
            throw new InvalidOperationException("Duplicate property accepted.");
        }
        catch (JsonException) { }
        Console.WriteLine("PASS per-output variant snapshots, rename, delete, copy, invalid archive and write recovery.");
    }

    private static void Require(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }
}
