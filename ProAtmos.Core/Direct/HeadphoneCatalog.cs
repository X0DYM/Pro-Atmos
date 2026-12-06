using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

internal sealed class CatalogPreset(string productId, HeadphoneCorrection correction)
{
    internal string ProductId => productId;
    internal string Id => correction.Id;
    internal string Author => correction.Author!;
    internal string Details => correction.Details!;
    internal string SourceUrl => correction.SourceUrl!;
    internal HeadphoneCorrection Correction => correction.Copy();
    internal int? RequiredPosition => HeadphonePresets.RequiredPosition(ProductId, Id);
}

internal sealed record CatalogProduct(string Id, string Brand, string Name, string Subtype,
    IReadOnlyList<CatalogPreset> Presets, string? ManufacturerUrl = null, double? ImpedanceOhms = null,
    double? DriverDiameterMm = null, HeadphoneDriverType DriverType = HeadphoneDriverType.Unknown)
{
    internal string DisplayName => Id == HeadphonePresets.DemoProductId ? HeadphonePresets.DemoModel :
        Name.StartsWith(Brand + " ", StringComparison.OrdinalIgnoreCase) ? Name : Brand + " " + Name;
    internal bool RequiresPhysicalSettings => HeadphonePresets.RequiresPhysicalSettings(Id);
    internal IReadOnlyList<string> ModelNumbers { get; init; } = [];
}

internal sealed class HeadphoneCatalog
{
    private readonly Dictionary<string, CatalogProduct> byId;
    private sealed record SearchEntry(string Name, string FullName, string[] Variants);
    private readonly SearchEntry[] searchKeys;
    internal IReadOnlyList<CatalogProduct> Products { get; }
    internal IReadOnlyList<string> Brands { get; }
    internal string Revision { get; }
    internal int PresetCount { get; }
    internal int OpraProductCount { get; }

    private HeadphoneCatalog(Dictionary<string, CatalogProduct> products, int opraProducts, int presets, string revision)
    {
        byId = products;
        OpraProductCount = opraProducts;
        PresetCount = presets;
        Revision = revision;
        Products = products.Values.OrderBy(p => p.Brand, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
        Brands = Products.Select(p => p.Brand).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        searchKeys = Products.Select(p => new SearchEntry(SearchKey(p.Name), SearchKey(p.DisplayName),
            p.Presets.Select(VariantKey).Concat(p.ModelNumbers.Select(SearchKey))
                .Distinct(StringComparer.Ordinal).ToArray())).ToArray();
    }

    internal CatalogProduct? FindProduct(string? id) => id is null ? null : byId.GetValueOrDefault(id);

    internal IReadOnlyList<CatalogProduct> Search(string query, string? brand = null, bool onlyAvailable = false)
    {
        string[] terms = QueryTerms(query);
        if (terms.Length == 0 && !string.IsNullOrWhiteSpace(query))
            return [];
        if (terms.Length == 0 && brand is null && !onlyAvailable)
            return Products;
        string phrase = string.Concat(terms);
        var exact = new List<CatalogProduct>();
        var prefix = new List<CatalogProduct>();
        var substring = new List<CatalogProduct>();
        var matches = new List<CatalogProduct>();
        for (int i = 0; i < Products.Count; i++)
        {
            var product = Products[i];
            if ((brand is not null && !string.Equals(brand, product.Brand, StringComparison.OrdinalIgnoreCase)) ||
                (onlyAvailable && product.Presets.Count == 0))
                continue;
            var entry = searchKeys[i];
            if (phrase == entry.Name || phrase == entry.FullName)
                exact.Add(product);
            else if (entry.Name.StartsWith(phrase, StringComparison.Ordinal) || entry.FullName.StartsWith(phrase, StringComparison.Ordinal))
                prefix.Add(product);
            else if (entry.FullName.Contains(phrase, StringComparison.Ordinal))
                substring.Add(product);
            else if (terms.All(term => entry.FullName.Contains(term, StringComparison.Ordinal)) ||
                entry.Variants.Any(variant => terms.All(term => entry.FullName.Contains(term, StringComparison.Ordinal) ||
                    variant.Contains(term, StringComparison.Ordinal))))
                matches.Add(product);
        }
        return [.. exact, .. prefix, .. substring, .. matches];
    }

    internal static CatalogPreset? FindUniqueVariant(CatalogProduct product, string query)
    {
        string model = SearchKey(product.DisplayName);
        string[] terms = QueryTerms(query).Where(term => !model.Contains(term, StringComparison.Ordinal)).ToArray();
        if (terms.Length == 0)
            return null;
        CatalogPreset? match = null;
        foreach (var preset in product.Presets)
        {
            string description = VariantKey(preset);
            if (!terms.All(term => description.Contains(term, StringComparison.Ordinal)))
                continue;
            if (match is not null)
                return null;
            match = preset;
        }
        return match;
    }

    private static string[] QueryTerms(string query) => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(SearchKey).Where(t => t.Length > 0).ToArray();

    private static string VariantKey(CatalogPreset preset) => SearchKey(preset.Author + " " + preset.Details);

    private static string SearchKey(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (char symbol in text.Normalize(NormalizationForm.FormKD))
            if (char.IsLetterOrDigit(symbol))
                result.Append(char.ToUpperInvariant(symbol));
        return result.ToString();
    }

    internal static HeadphoneCatalog Parse(Stream jsonl, string revision, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        var vendors = new Dictionary<string, string>(StringComparer.Ordinal);
        var models = new Dictionary<string, (string Vendor, string Name, string Subtype)>(StringComparer.Ordinal);
        var byProduct = new Dictionary<string, List<CatalogPreset>>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using var reader = new StreamReader(jsonl, new UTF8Encoding(false, true), false, 8192, leaveOpen: true);
        try
        {
            while (reader.ReadLine() is { } line)
            {
                cancellation.ThrowIfCancellationRequested();
                if (line.Length > 65536)
                    throw new InvalidDataException(Text("Catalog.RowLength"));
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                string id = RequiredText(root, "id", 120);
                if (!ids.Add(id))
                    throw new InvalidDataException(Text("Catalog.DuplicateId", id));
                var data = root.GetProperty("data");
                switch (RequiredText(root, "type"))
                {
                    case "vendor":
                        vendors.Add(id, RequiredText(data, "name", 120));
                        break;
                    case "product":
                        if (RequiredText(data, "type") != "headphones")
                            throw new InvalidDataException(Text("Catalog.UnknownDevice"));
                        models.Add(id, (RequiredText(data, "vendor_id"), RequiredText(data, "name", 120),
                            RequiredText(data, "subtype")));
                        break;
                    case "eq":
                        var preset = ReadPreset(data, id, revision);
                        if (!byProduct.TryGetValue(preset.ProductId, out var variants))
                            byProduct.Add(preset.ProductId, variants = []);
                        variants.Add(preset);
                        break;
                    default:
                        throw new InvalidDataException(Text("Catalog.UnknownRow"));
                }
            }
            if (vendors.Count == 0 || models.Count == 0 || byProduct.Count == 0 || byProduct.Keys.Any(k => !models.ContainsKey(k)))
                throw new InvalidDataException(Text("Catalog.Incomplete"));
            var products = new Dictionary<string, CatalogProduct>(StringComparer.Ordinal);
            foreach (var (id, model) in models)
            {
                if (!vendors.TryGetValue(model.Vendor, out string? brand) || !id.StartsWith(model.Vendor + "::", StringComparison.Ordinal))
                    throw new InvalidDataException(Text("Catalog.WrongVendor", id));
                var entries = byProduct.GetValueOrDefault(id);
                var variants = entries?.OrderBy(p => p.Author, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.Details, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray() ?? [];
                products.Add(id, new(id, brand, model.Name, model.Subtype, variants));
            }
            AddManufacturerModels(products);
            return new(products, models.Count, byProduct.Values.Sum(entries => entries.Count), revision);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or ArgumentException or
            InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException(Text("Catalog.Read"), ex);
        }
    }

    private static void AddManufacturerModels(Dictionary<string, CatalogProduct> products)
    {
        using var stream = typeof(HeadphoneCatalog).Assembly.GetManifestResourceStream("ProAtmos.ManufacturerCatalog.jsonl")
            ?? throw new InvalidDataException(Text("Catalog.MissingManufacturerIndex"));
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        while (reader.ReadLine() is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            string brand = RequiredText(row, "brand", 120), name = RequiredText(row, "model", 120);
            string url = Https(RequiredText(row, "url", 2048));
            string[] modelNumbers = row.TryGetProperty("modelNumbers", out var numbers)
                ? numbers.EnumerateArray().Select(number => number.GetString() is { Length: > 0 and <= 48 } value &&
                    !value.Any(char.IsControl) ? value : throw new InvalidDataException(Text("Catalog.InvalidModelNumber"))).ToArray()
                : [];
            double? impedance = PositiveNumber(row, "impedanceOhms"), diameter = PositiveNumber(row, "driverDiameterMm");
            var driver = HeadphoneDriverType.Unknown;
            if (row.TryGetProperty("driverType", out _) &&
                (!Enum.TryParse(RequiredText(row, "driverType"), out driver) || !Enum.IsDefined(driver)))
                throw new InvalidDataException(Text("Catalog.UnknownDriver"));
            if (row.TryGetProperty("opraProductId", out var linked) &&
                products.TryGetValue(linked.GetString()!, out var measured))
            {
                if (!string.Equals(measured.Brand, brand, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Text("Catalog.VendorMismatch"));
                products[measured.Id] = measured with { ManufacturerUrl = url, ImpedanceOhms = impedance,
                    DriverDiameterMm = diameter, DriverType = driver, ModelNumbers = modelNumbers };
            }
            else
            {
                string id = "manufacturer::" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(brand + "\n" + name)));
                products.Add(id, new CatalogProduct(id, brand, name, "", [], url, impedance, diameter, driver)
                    { ModelNumbers = modelNumbers });
            }
        }
    }

    private static CatalogPreset ReadPreset(JsonElement data, string id, string revision)
    {
        string productId = RequiredText(data, "product_id", 120);
        if (!HeadphonePresets.TryGetProductId(id, out string owner) || owner != productId || RequiredText(data, "type") != "parametric_eq")
            throw new InvalidDataException(Text("Catalog.WrongPreset", id));
        var parameters = data.GetProperty("parameters");
        var values = parameters.GetProperty("bands");
        if (values.GetArrayLength() is < 1 or > DirectEffectSettings.MaximumBands)
            throw new InvalidDataException(Text("Catalog.InvalidBandCount", id));
        string author = RequiredText(data, "author");
        string details = data.TryGetProperty("details", out _) ? RequiredText(data, "details") : "";
        var parts = productId.Split("::");
        string path = "https://github.com/opra-project/OPRA/blob/" + revision + "/database/vendors/" +
                      Uri.EscapeDataString(parts[0]) + "/products/" + Uri.EscapeDataString(parts[1]) +
                      "/eq/" + Uri.EscapeDataString(id[(id.IndexOf("::", StringComparison.Ordinal) + 2)..]) + "/info.json";
        string source = data.TryGetProperty("link", out var link) ? Https(link.GetString()) : path;
        var correction = new HeadphoneCorrection(id, revision, parameters.GetProperty("gain_db").GetDouble(),
            values.EnumerateArray().Select(band => ReadBand(band, id)).ToArray(), author, details, source);
        correction.Validate();
        return new(productId, correction);
    }

    private static EqBand ReadBand(JsonElement band, string id)
    {
        double hz = band.GetProperty("frequency").GetDouble();
        string kind = RequiredText(band, "type");
        if (kind == "low_pass" && band.GetProperty("slope").GetDouble() == 12)
        {
            double q = (id, hz) switch
            {
                ("fostex:t_x0::oratory1990_harman_target", 15000) => 1,
                ("64_audio:n8::oratory1990_harman_target", 12500) or
                ("sennheiser:momentum_true_wireless::oratory1990_harman_target", 8000) or
                ("tin_hifi:p1::oratory1990_harman_target", 11000) or
                ("tin_hifi:p1::oratory1990_usound_target", 12000) => 0.7,
                _ => throw new InvalidDataException(Text("Catalog.UnknownFilterQ", id))
            };
            return new(EqBandType.LowPass, hz, 0, q);
        }
        var type = kind switch
        {
            "peak_dip" => EqBandType.Peak, "low_shelf" => EqBandType.LowShelf, "high_shelf" => EqBandType.HighShelf,
            _ => throw new InvalidDataException(Text("Catalog.UnsupportedBand", kind))
        };
        return new(type, hz, band.TryGetProperty("gain_db", out var gain) ? gain.GetDouble() : 0,
            band.GetProperty("q").GetDouble());
    }

    private static string RequiredText(JsonElement entry, string name, int maximum = 512)
    {
        string? value = entry.GetProperty(name).GetString();
        return !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl) ? value :
            throw new InvalidDataException(Text("Catalog.InvalidField", name));
    }

    private static double? PositiveNumber(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var field))
            return null;
        double value = field.GetDouble();
        return double.IsFinite(value) && value > 0 ? value : throw new InvalidDataException(Text("Catalog.InvalidValue", name));
    }

    private static string Https(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
            ? link! : throw new InvalidDataException(Text("Catalog.InvalidLink"));
}
