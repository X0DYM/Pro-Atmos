using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

internal static class HeadphoneCatalogStore
{
    private const int MaximumSize = 64 * 1024 * 1024;
    private const string Api = "https://api.github.com/repos/opra-project/OPRA";
    private const string Raw = "https://raw.githubusercontent.com/opra-project/OPRA";
    private const string Mirror = "https://opra.roonlabs.net/database_v1.jsonl";
    private const string Database = "dist/database_v1.jsonl";
    private const string SnapshotSha256 = "5C4CF9E2F71C696BF4FC5B4D1A46C57F31C6D0041552C2146FCD1413596FD210";
    private const int SnapshotSize = 12636756;
    private static readonly Lazy<HeadphoneCatalog> Offline = new(LoadBundle);
    internal static HeadphoneCatalog Bundled => Offline.Value;

    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProAtmos", "catalogs",
        $"opra-v1-{HeadphonePresets.Snapshot}.zip");
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        DefaultRequestHeaders = { { "User-Agent", "Pro-Atmos" } },
        MaxResponseContentBufferSize = MaximumSize,
        Timeout = TimeSpan.FromSeconds(25)
    };

    internal static HeadphoneCatalog Load() => Load(CachePath);

    internal static HeadphoneCatalog Load(string cachePath) => TryReadCache(cachePath) ?? Bundled;

    private static HeadphoneCatalog LoadBundle()
    {
        using var resource = typeof(HeadphoneCatalogStore).Assembly.GetManifestResourceStream("ProAtmos.OpraCatalog.gz")
            ?? throw new InvalidDataException(Text("Catalog.BundledMissing"));
        using var inflated = new GZipStream(resource, CompressionMode.Decompress);
        byte[] bytes = ReadPayload(inflated, SnapshotSize);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != SnapshotSha256)
            throw new InvalidDataException(Text("Catalog.BundledHash"));
        using var payload = new MemoryStream(bytes, writable: false);
        return HeadphoneCatalog.Parse(payload, HeadphonePresets.Snapshot);
    }

    internal static Task<HeadphoneCatalog> RefreshAsync(CancellationToken cancellation) =>
        RefreshAsync(Client, CachePath, cancellation);

    internal static async Task<HeadphoneCatalog> RefreshAsync(HttpClient client, string cachePath,
        CancellationToken cancellation)
    {
        string revision;
        using (var head = await FetchMetadata(client, $"{Api}/git/ref/heads/main", cancellation).ConfigureAwait(false))
        {
            if (!head.RootElement.TryGetProperty("object", out var target) || target.ValueKind != JsonValueKind.Object ||
                !target.TryGetProperty("type", out var kind) || kind.ValueKind != JsonValueKind.String ||
                kind.GetString() != "commit")
                throw new InvalidDataException(Text("Catalog.RemoteRevision"));
            revision = ReadSha(target);
        }

        if (TryReadCache(cachePath, revision, cancellation) is { } current)
            return current;
        if (revision == HeadphonePresets.Snapshot && !File.Exists(cachePath))
        {
            cancellation.ThrowIfCancellationRequested();
            return Bundled;
        }

        string blob;
        int size;
        using (var file = await FetchMetadata(client, $"{Api}/contents/{Database}?ref={revision}", cancellation)
                   .ConfigureAwait(false))
        {
            var item = file.RootElement;
            blob = ReadSha(item);
            if (!item.TryGetProperty("size", out var length) || length.ValueKind != JsonValueKind.Number ||
                !length.TryGetInt32(out size) || size is < 1 or > MaximumSize)
                throw new InvalidDataException(Text("Catalog.RemoteSize"));
        }

        byte[] bytes;
        try
        {
            bytes = await Download(client, Mirror, blob, size, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellation.IsCancellationRequested &&
            ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            bytes = await Download(client, $"{Raw}/{revision}/{Database}", blob, size, cancellation)
                .ConfigureAwait(false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath))!);
        string staging = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                using (var entry = archive.CreateEntry($"{revision}/{blob}.jsonl", CompressionLevel.Fastest).Open())
                    await entry.WriteAsync(bytes, cancellation).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            var catalog = ReadCache(staging, revision, cancellation)
                ?? throw new InvalidDataException(Text("Catalog.RevisionVerification"));
            cancellation.ThrowIfCancellationRequested();
            File.Move(staging, cachePath, overwrite: true);
            return catalog;
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private static async Task<JsonDocument> FetchMetadata(HttpClient client, string url, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Accept", "application/vnd.github.object+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await client.SendAsync(request, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        try
        {
            var result = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
            if (result.RootElement.ValueKind == JsonValueKind.Object)
                return result;
            result.Dispose();
            throw new InvalidDataException(Text("Catalog.RemoteFormat"));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(Text("Catalog.ReadDescription"), ex);
        }
    }

    private static string ReadSha(JsonElement record)
    {
        if (record.TryGetProperty("sha", out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { } sha && IsSha(sha))
            return sha;
        throw new InvalidDataException(Text("Catalog.RemoteId"));
    }

    private static bool IsSha(string value) =>
        value.Length == 40 && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static async Task<byte[]> Download(HttpClient client, string url, string blob, int size,
        CancellationToken cancellation)
    {
        byte[] bytes = await client.GetByteArrayAsync(url, cancellation).ConfigureAwait(false);
        if (bytes.Length != size || !MatchesBlob(bytes, blob))
            throw new InvalidDataException(Text("Catalog.RemoteMismatch"));
        return bytes;
    }

    private static bool MatchesBlob(byte[] bytes, string blob)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"blob {bytes.Length}\0")));
        hash.AppendData(bytes);
        return string.Equals(Convert.ToHexString(hash.GetHashAndReset()), blob, StringComparison.OrdinalIgnoreCase);
    }

    private static HeadphoneCatalog? TryReadCache(string path, string? revision = null,
        CancellationToken cancellation = default)
    {
        try { return ReadCache(path, revision, cancellation); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static HeadphoneCatalog? ReadCache(string path, string? requiredRevision, CancellationToken cancellation)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > MaximumSize + 1024 * 1024)
            throw new InvalidDataException(Text("Catalog.CacheSize"));
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (archive.Entries.Count != 1)
            throw new InvalidDataException(Text("Catalog.CacheBad"));
        var entry = archive.Entries[0];
        string[] name = entry.FullName.Split('/');
        if (name.Length != 2 || !IsSha(name[0]) || !name[1].EndsWith(".jsonl", StringComparison.Ordinal) ||
            !IsSha(name[1][..^6]) || entry.Length is < 1 or > MaximumSize)
            throw new InvalidDataException(Text("Catalog.CacheVersion"));
        if (requiredRevision is not null && requiredRevision != name[0])
            return null;

        using var contents = entry.Open();
        byte[] bytes = ReadPayload(contents, (int)entry.Length);
        if (!MatchesBlob(bytes, name[1][..^6]))
            throw new InvalidDataException(Text("Catalog.CacheHash"));
        using var data = new MemoryStream(bytes, writable: false);
        return HeadphoneCatalog.Parse(data, name[0], cancellation);
    }

    private static byte[] ReadPayload(Stream source, int length)
    {
        byte[] bytes = new byte[length];
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1)
            throw new InvalidDataException(Text("Catalog.CacheLength"));
        return bytes;
    }
}
