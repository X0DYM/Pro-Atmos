using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ProAtmos.Direct;

internal static class HeadphoneCatalogChecks
{
    private const string SourceSha256 = "5C4CF9E2F71C696BF4FC5B4D1A46C57F31C6D0041552C2146FCD1413596FD210";

    internal static void Run()
    {
        using var resource = typeof(HeadphonePresets).Assembly.GetManifestResourceStream("ProAtmos.OpraCatalog.gz")
            ?? throw new InvalidDataException("The application is missing the bundled OPRA snapshot.");
        using var compressed = new GZipStream(resource, CompressionMode.Decompress);
        using var source = new MemoryStream();
        compressed.CopyTo(source);
        source.Position = 0;
        Require(Convert.ToHexString(SHA256.HashData(source)) == SourceSha256, "The bundled OPRA release changed.");
        using var parserInput = new MemoryStream(source.GetBuffer(), 0, checked((int)source.Length), writable: false);
        var catalog = HeadphoneCatalog.Parse(parserInput, HeadphonePresets.Snapshot);
        source.Position = 0;
        CheckEverySourceRecord(source, catalog);
        CheckManufacturerRows(catalog);
        CheckSearch(catalog);
        CheckProfileLifecycle(catalog);
        HeadphoneCatalogStoreChecks.Run();
        Console.WriteLine("PASS complete offline OPRA index, 12,594 curves, 122,872 bands, search and saved variants.");
    }

    private static void CheckEverySourceRecord(Stream source, HeadphoneCatalog catalog)
    {
        using var reader = new StreamReader(source);
        var vendors = new Dictionary<string, string>(StringComparer.Ordinal);
        var products = new Dictionary<string, string>(StringComparer.Ordinal);
        var curves = catalog.Products.SelectMany(p => p.Presets).ToDictionary(p => p.Id, StringComparer.Ordinal);
        int curveCount = 0, bandCount = 0;
        while (reader.ReadLine() is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            string id = row.GetProperty("id").GetString()!;
            var data = row.GetProperty("data");
            switch (row.GetProperty("type").GetString())
            {
                case "vendor":
                    vendors.Add(id, data.GetProperty("name").GetString()!);
                    break;
                case "product":
                    var product = catalog.FindProduct(id) ?? throw new InvalidDataException("Missing product " + id);
                    products.Add(id, data.GetProperty("vendor_id").GetString()!);
                    Require(product.Name == data.GetProperty("name").GetString() &&
                            product.Subtype == data.GetProperty("subtype").GetString(), "Changed product " + id);
                    break;
                case "eq":
                    var curve = curves[id];
                    var correction = curve.Correction;
                    var parameters = data.GetProperty("parameters");
                    Require(curve.ProductId == data.GetProperty("product_id").GetString() &&
                            curve.Author == data.GetProperty("author").GetString() &&
                            curve.Details == data.GetProperty("details").GetString(), "Wrong preset attribution " + id);
                    Require(Uri.TryCreate(curve.SourceUrl, UriKind.Absolute, out var url) && url.Scheme == "https",
                        "Missing source link " + id);
                    if (data.TryGetProperty("link", out var link))
                        Require(curve.SourceUrl == link.GetString(), "Incorrect author link " + id);
                    Require(correction.Id == id && correction.Revision == HeadphonePresets.Snapshot &&
                            correction.PreampDb == parameters.GetProperty("gain_db").GetDouble(),
                        "Changed filter identity or preamp " + id);
                    var bands = parameters.GetProperty("bands");
                    Require(correction.Bands.Length == bands.GetArrayLength(), "Lost filter " + id);
                    for (int i = 0; i < correction.Bands.Length; i++)
                        CheckBand(id, bands[i], correction.Bands[i]);
                    bandCount += correction.Bands.Length;
                    curveCount++;
                    break;
            }
        }

        Require(vendors.Count == 714 && products.Count == 6230 && catalog.OpraProductCount == products.Count && curveCount == 12594 &&
                catalog.PresetCount == curveCount && curves.Count == curveCount && bandCount == 122872,
            "The shipped catalog is incomplete or contains fabricated corrections.");
        foreach (var (id, vendor) in products)
        {
            var product = catalog.FindProduct(id)!;
            Require(product.Brand.Equals(vendors[vendor], StringComparison.OrdinalIgnoreCase) &&
                    product.Presets.All(curve => curve.ProductId == id), "Wrong vendor or curve association " + id);
        }
        foreach (var (brand, models, presets) in new[] {
            ("logitech", 30, 41), ("razer", 36, 48), ("beyerdynamic", 137, 348), ("kz", 109, 275) })
        {
            var branded = products.Where(p => p.Value == brand).Select(p => catalog.FindProduct(p.Key)!).ToArray();
            Require(branded.Length == models && branded.Sum(p => p.Presets.Count) == presets,
                "Unexpected OPRA coverage for " + brand);
        }
    }

    private static void CheckBand(string id, JsonElement source, EqBand actual)
    {
        var type = source.GetProperty("type").GetString() switch
        {
            "peak_dip" => EqBandType.Peak,
            "low_shelf" => EqBandType.LowShelf,
            "high_shelf" => EqBandType.HighShelf,
            "low_pass" => EqBandType.LowPass,
            _ => throw new InvalidDataException("Unknown source filter " + id)
        };
        double hz = source.GetProperty("frequency").GetDouble();
        if (type == EqBandType.LowPass)
        {
            (double expectedHz, double q) = id switch
            {
                "sennheiser:momentum_true_wireless::oratory1990_harman_target" => (8000, 0.7),
                "tin_hifi:p1::oratory1990_harman_target" => (11000, 0.7),
                "tin_hifi:p1::oratory1990_usound_target" => (12000, 0.7),
                "fostex:t_x0::oratory1990_harman_target" => (15000, 1),
                "64_audio:n8::oratory1990_harman_target" => (12500, 0.7),
                _ => throw new InvalidDataException("Unexpected low-pass " + id)
            };
            Require(hz == expectedHz && source.GetProperty("slope").GetDouble() == 12 &&
                    actual == new EqBand(type, hz, 0, q), "Incorrect low-pass transfer " + id);
            return;
        }
        Require(actual == new EqBand(type, hz, source.GetProperty("gain_db").GetDouble(),
                    source.GetProperty("q").GetDouble()), "Changed filter parameters " + id);
    }

    private static void CheckSearch(HeadphoneCatalog catalog)
    {
        var wired = catalog.Search("G Pro X", "Logitech", onlyAvailable: true);
        Require(wired.Any(p => p.Id == "logitech::g_pro_x_usb") && wired.Any(p => p.Id == "logitech::g_pro_x_35mm_jack") &&
                wired.All(p => p.Brand == "Logitech" && p.Presets.Count > 0),
            "The analog and USB models must be findable as separate products.");
        Require(catalog.Search("G Pro X 3.5mm Jack", "Logitech").Any(p => p.Id == "logitech::g_pro_x") &&
                catalog.Search("G Pro X USB", "Logitech").Any(p => p.Id == "logitech::g_pro_x"),
            "Search must also find connection modes documented only on the measurement.");
        var proX = catalog.FindProduct("logitech::g_pro_x")!;
        Require(HeadphoneCatalog.FindUniqueVariant(proX, "G Pro X USB")?.Id == "logitech:g_pro_x::autoeq_filk_usb" &&
                HeadphoneCatalog.FindUniqueVariant(proX, "G Pro X") is null &&
                HeadphoneCatalog.FindUniqueVariant(proX, "G Pro X Filk") is null,
            "A specific variant query must suggest only an unambiguous measurement.");
        var sony = catalog.Search("wh1000xm6", "Sony");
        Require(sony.Any(p => p.Id == "sony::wh_1000xm6") && sony.Any(p => p.Id == "sony::wh_1000_xm_6"),
            "Compact spelling lost same-name model records.");
        const string noCurve = "sennheiser::momentum_in_ear_tg_target";
        Require(catalog.FindProduct(noCurve)?.Presets.Count == 0 &&
                catalog.Search("momentum in ear tg").Any(p => p.Id == noCurve) &&
                !catalog.Search("momentum in ear tg", onlyAvailable: true).Any(p => p.Id == noCurve),
            "The catalog-only Sennheiser must remain visible with an honest availability indicator.");
        Require(catalog.Search("  ", "KZ", onlyAvailable: true).Count == 109 &&
                catalog.Search("---").Count == 0 && catalog.Search("unlisted-fixture-9fd92eb4").Count == 0,
            "Empty, punctuation-only or absent model query failed.");
        var manufacturer = catalog.Search("BlackShark V3 Pro", "Razer")
            .Single(p => p.Name.Equals("BlackShark V3 Pro", StringComparison.OrdinalIgnoreCase));
        Require(manufacturer.Presets.Count == 0 && manufacturer.ManufacturerUrl?.Contains("razer.com/", StringComparison.Ordinal) == true &&
                catalog.Search("BlackShark V3 Pro")[0].Id == manufacturer.Id &&
                catalog.Search("BlackShark V3 Pro", "Razer", onlyAvailable: true).All(p => p.Id != manufacturer.Id),
            "The exact manufacturer-only model must lead the search with its source and real availability.");
    }

    private static void CheckManufacturerRows(HeadphoneCatalog catalog)
    {
        var apple = catalog.Products.Where(p => p.Brand == "Apple" && p.ModelNumbers.Count != 0).ToArray();
        Require(apple.Length == 14 && apple.SelectMany(p => p.ModelNumbers).Distinct().Count() == 32,
            "The Apple model index must cover the 14 verified variants and their 32 unique headphone model numbers.");
        foreach (var product in apple)
        {
            foreach (string number in product.ModelNumbers)
                Require(catalog.Search("Apple " + number, "Apple").Single().Id == product.Id,
                    "The model number resolved to a different AirPods variant: " + number);
        }
        Require(catalog.Search("A3053", "Apple", onlyAvailable: true).Count == 0 &&
                catalog.Search("A3056", "Apple", onlyAvailable: true).Count == 0 &&
                catalog.Search("A3053", "Apple").Single().Name == "AirPods 4" &&
                catalog.Search("A3056", "Apple").Single().Name == "AirPods 4 (ANC)",
            "The mixed AirPods 4 measurement set must not be assigned to either exact model number.");
        using var resource = typeof(HeadphonePresets).Assembly.GetManifestResourceStream("ProAtmos.ManufacturerCatalog.jsonl")
            ?? throw new InvalidDataException("The application is missing the manufacturer catalog.");
        using var reader = new StreamReader(resource);
        while (reader.ReadLine() is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            string brand = row.GetProperty("brand").GetString()!;
            string model = row.GetProperty("model").GetString()!;
            string url = row.GetProperty("url").GetString()!;
            var results = catalog.Search(model, brand);
            var found = row.TryGetProperty("opraProductId", out var linked)
                ? results.Single(p => p.ManufacturerUrl == url && p.Id == linked.GetString())
                : results.Single(p => p.ManufacturerUrl == url && p.Name == model && p.Presets.Count == 0);
            double? impedance = row.TryGetProperty("impedanceOhms", out var ohms) ? ohms.GetDouble() : null;
            double? diameter = row.TryGetProperty("driverDiameterMm", out var mm) ? mm.GetDouble() : null;
            var driver = row.TryGetProperty("driverType", out var kind) ? Enum.Parse<HeadphoneDriverType>(kind.GetString()!)
                : HeadphoneDriverType.Unknown;
            Require(found.ImpedanceOhms == impedance && found.DriverDiameterMm == diameter && found.DriverType == driver,
                $"Manufacturer specifications changed or were inferred for {brand} {model}.");
        }
    }

    private static void CheckProfileLifecycle(HeadphoneCatalog catalog)
    {
        var product = catalog.FindProduct("logitech::g_pro_x_usb")!;
        var preset = product.Presets.Single();
        var editable = preset.Correction;
        var firstBand = editable.Bands[0];
        editable.Bands[0] = firstBand with { Enabled = false };
        Require(preset.Correction.Bands[0] == firstBand, "Editing a returned profile changed another catalog reader.");
        var profile = new HeadphoneProfile(product.DisplayName, null, null, HeadphoneDriverType.Unknown,
            HeadphonePads.Unknown, null, null, null, CatalogProductId: product.Id, SelectedPresetId: preset.Id);
        var original = preset.Correction with { Revision = "older-release", PreampDb = -11.25 };
        var enabled = profile.WithCorrection(original);
        enabled.Validate();
        var disabled = JsonSerializer.Deserialize<HeadphoneProfile>(JsonSerializer.Serialize(enabled.WithoutCorrection()))!;
        disabled.Validate();
        var restored = HeadphonePresets.GetMatchingPreset(disabled);
        Require(disabled.Correction is null && disabled.CatalogProductId == product.Id && disabled.SelectedPresetId == preset.Id &&
                restored?.Id == original.Id && restored.Revision == original.Revision &&
                restored.Author == preset.Author && restored.Details == preset.Details && restored.SourceUrl == preset.SourceUrl &&
                restored.PreampDb == original.PreampDb && restored.Bands.SequenceEqual(original.Bands),
            "Disable, save and reopen lost the selected correction, its attribution or its revision.");
        var analog = catalog.FindProduct("logitech::g_pro_x_35mm_jack")!;
        var stale = disabled with { CatalogProductId = analog.Id, Model = analog.DisplayName };
        Require(HeadphonePresets.GetMatchingPreset(stale) is null,
            "Changing from USB to the analog model offered the previous model’s filters.");
        RejectProfile(stale);

        var custom = catalog.FindProduct("beyerdynamic::custom_one_pro")!;
        var second = custom.Presets.Where(p => p.RequiredPosition == 2).ToArray();
        Require(second.Length == 2, "Both source measurements for switch position two must be present.");
        foreach (var choice in second)
        {
            var exact = new HeadphoneProfile(HeadphonePresets.DemoModel, 16, null, HeadphoneDriverType.Dynamic,
                HeadphonePads.Stock, 2, 2, choice.Correction, custom.Id, choice.Id);
            exact.Validate();
            RejectProfile(exact with { RightSlider = 3 });
            RejectProfile(exact with { Pads = HeadphonePads.Replacement });
        }
    }

    private static void RejectProfile(HeadphoneProfile invalid)
    {
        try { invalid.Validate(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Accepted incompatible model or hardware settings for " + invalid.SelectedPresetId);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
