using System.Text.Json.Nodes;
using ProAtmos.Direct;

internal static class PortableProfileChecks
{
    internal static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ProAtmosTransfer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "fixture.proatmos.json");
            string damaged = Path.Combine(directory, "damaged.proatmos.json");
            var correction = HeadphonePresets.OfflinePresets()[4];
            var headphones = new HeadphoneProfile(HeadphonePresets.DemoModel, 16, null, HeadphoneDriverType.Dynamic,
                HeadphonePads.Stock, 4, 4, correction);
            var bands = new EqBand[] { new(EqBandType.Peak, 633, -3, 1.24, EqChannel.Left) };
            var effects = new DirectEffectSettings(Spatial: true, GainDb: 3, Bands: bands,
                HeadphoneCorrection: correction, RoomStyle: RoomStyle.Wide, DepthPercent: 71,
                UseLegacyHeadroom: false, UsePostProcessingGain: true);
            PortableOutputProfile.Create(effects, headphones).Write(file);
            var encoded = File.ReadAllText(file);
            var saved = PortableOutputProfile.Read(file);
            Check(saved.Effects is { HeadphoneCorrection: null, Spatial: true, RoomStyle: RoomStyle.Wide,
                DepthPercent: 71, GainDb: 3, UsePostProcessingGain: true, UseLegacyHeadroom: false } &&
                saved.Effects.Bands!.SequenceEqual(bands), "Portable file lost device EQ/room/level.");
            Check(saved.Headphones is { ImpedanceOhms: 16, LeftSlider: 4, RightSlider: 4, Correction: { } stored } &&
                stored.Id == correction.Id && stored.Revision == correction.Revision &&
                stored.PreampDb == correction.PreampDb && stored.Bands.SequenceEqual(correction.Bands),
                "Portable file changed custom headphone configuration or filters.");
            Check(!encoded.Contains("EndpointId", StringComparison.OrdinalIgnoreCase), "Portable file leaks endpoint identity.");

            var broken = JsonNode.Parse(encoded)!.AsObject();
            broken["Version"] = 3;
            Reject(broken.ToString());
            broken["Version"] = 1;
            File.WriteAllText(damaged, broken.ToString());
            Check(PortableOutputProfile.Read(damaged).Headphones?.Correction?.EffectiveStrengthPercent == 100,
                "A version 1 profile must retain full correction.");
            broken["Effects"]!.AsObject().Remove("DepthPercent");
            Reject(broken.ToString());
            broken = JsonNode.Parse(encoded)!.AsObject();
            broken["Headphones"]!["RightSlider"] = 3;
            Reject(broken.ToString());
            broken = JsonNode.Parse(encoded)!.AsObject();
            broken["Effects"]!["GainDb"] = 100;
            Reject(broken.ToString());
            Reject(encoded.Insert(encoded.IndexOf('{') + 1, "\"Version\":1,"));
            Reject(encoded[..^6]);
            Reject(new string(' ', 512 * 1024 + 1));
            Check(File.ReadAllText(file) == encoded, "Invalid profile changed known-good export.");

            var approximate = headphones with { Pads = HeadphonePads.Unknown,
                Correction = correction with { ApproximateMatch = true, StrengthPercent = 25 } };
            PortableOutputProfile.Create(effects with { HeadphoneBassDb = 4 }, approximate).Write(file);
            Check(PortableOutputProfile.Read(file) is { Version: 2, Effects.HeadphoneBassDb: 4,
                Headphones: { Pads: HeadphonePads.Unknown, Correction: { ApproximateMatch: true, StrengthPercent: 25 } } },
                "Version 2 lost saved bass or explicit approximation.");
            broken = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            broken["Version"] = 1;
            Reject(broken.ToString());
            broken["Version"] = 2;
            broken["Headphones"]!["RightSlider"] = 3;
            Reject(broken.ToString());
            broken["Headphones"]!["RightSlider"] = 4;
            broken["Headphones"]!["Correction"]!["StrengthPercent"] = 101;
            Reject(broken.ToString());

            PortableOutputProfile.Create(effects with { GainDb = 0, UsePostProcessingGain = false }, null).Write(file);
            Check(PortableOutputProfile.Read(file) is { Headphones: null, Effects.GainDb: 0 },
                "Could not atomically overwrite a valid export.");
            Check(Directory.GetFiles(directory).Length == 2, "Temporary export not removed.");
            Console.WriteLine("PASS portable output profile round-trip, validation, versioning and atomic replacement.");

            void Reject(string content)
            {
                File.WriteAllText(damaged, content);
                try { PortableOutputProfile.Read(damaged); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Invalid portable profile was accepted.");
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void Check(bool success, string message)
    {
        if (!success)
            throw new InvalidOperationException(message);
    }
}
