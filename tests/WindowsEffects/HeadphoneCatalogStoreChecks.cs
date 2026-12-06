using System.IO.Compression;
using System.Net;
using System.Text.Json;
using ProAtmos.Direct;

internal static class HeadphoneCatalogStoreChecks
{
    internal static void Run() => CheckAsync().GetAwaiter().GetResult();

    private static async Task CheckAsync()
    {
        var directory = Directory.CreateTempSubdirectory("ProAtmos-opra-");
        string path = Path.Combine(directory.FullName, "catalog.zip");
        try
        {
            var bundled = HeadphoneCatalogStore.Load(path);
            Require(bundled.Revision == HeadphonePresets.Snapshot && !File.Exists(path),
                "Offline startup must use the installed OPRA snapshot without creating a cache.");
            using var embedded = typeof(HeadphonePresets).Assembly.GetManifestResourceStream("ProAtmos.OpraCatalog.gz")!;
            using var gzip = new GZipStream(embedded, CompressionMode.Decompress);
            using var raw = new MemoryStream();
            gzip.CopyTo(raw);
            byte[] data = raw.ToArray();
            const string actualBlob = "8de4b39ee5a2a26fab1e1abc71ba95e52dd03bcc";
            using var server = new Fixture(HeadphonePresets.Snapshot, actualBlob, data);
            using var http = new HttpClient(server);
            var confirmed = await HeadphoneCatalogStore.RefreshAsync(http, path, default);
            Require(ReferenceEquals(bundled, confirmed) && server.DatabaseRequests == 0,
                "Checking an unchanged release must reuse the bundled snapshot.");

            server.Revision = new string('a', 40);
            byte[] prefix = data[..(1 + Array.IndexOf(data, (byte)'\n'))];
            server.MirrorBody = prefix;
            var updated = await HeadphoneCatalogStore.RefreshAsync(http, path, default);
            Require(updated.Revision == server.Revision && server.RawRequests == 1,
                "A stale mirror must fall back to the immutable source for the requested commit.");
            byte[] goodCache = File.ReadAllBytes(path);
            Require(HeadphoneCatalogStore.Load(path).Revision == updated.Revision,
                "Restart must restore the refreshed catalog without a network request.");

            server.Revision = new string('b', 40);
            server.RawBody = prefix;
            await MustFail<InvalidDataException>(() => HeadphoneCatalogStore.RefreshAsync(http, path, default));
            Require(File.ReadAllBytes(path).SequenceEqual(goodCache),
                "A valid JSONL prefix from both servers replaced the complete cache.");

            byte[] wrongSchema = "{}\n"u8.ToArray();
            server.Size = wrongSchema.Length;
            server.RawBody = server.MirrorBody = wrongSchema;
            server.Blob = "0967ef424bce6791893e9a57bb952f80fd536e93";
            await MustFail<InvalidDataException>(() => HeadphoneCatalogStore.RefreshAsync(http, path, default));
            Require(File.ReadAllBytes(path).SequenceEqual(goodCache) && !directory.EnumerateFiles("*.tmp").Any(),
                "A failed update left staged data or changed the previous cache.");

            using var cancellation = new CancellationTokenSource();
            server.CancelOnDownload = cancellation;
            await MustFail<OperationCanceledException>(() =>
                HeadphoneCatalogStore.RefreshAsync(http, path, cancellation.Token));
            Require(File.ReadAllBytes(path).SequenceEqual(goodCache),
                "A cancelled update replaced the previous catalog.");

            File.WriteAllBytes(path, goodCache[..(goodCache.Length / 2)]);
            Require(ReferenceEquals(bundled, HeadphoneCatalogStore.Load(path)),
                "A damaged ZIP must recover with the bundled catalog.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
        Console.WriteLine("PASS OPRA offline restart, immutable downloads, cancellation and atomic cache recovery.");
    }

    private static async Task MustFail<TException>(Func<Task<HeadphoneCatalog>> action) where TException : Exception
    {
        try { await action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private sealed class Fixture(string revision, string blob, byte[] bytes) : HttpMessageHandler
    {
        internal string Revision = revision;
        internal string Blob = blob;
        internal int Size = bytes.Length;
        internal byte[] MirrorBody = bytes;
        internal byte[] RawBody = bytes;
        internal int RawRequests;
        internal int DatabaseRequests;
        internal CancellationTokenSource? CancelOnDownload;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!;
            byte[] result;
            if (url.AbsolutePath.EndsWith("/git/ref/heads/main", StringComparison.Ordinal))
                result = JsonSerializer.SerializeToUtf8Bytes(new { @object = new { type = "commit", sha = Revision } });
            else if (url.Host == "api.github.com" && url.Query == "?ref=" + Revision)
                result = JsonSerializer.SerializeToUtf8Bytes(new { sha = Blob, size = Size });
            else
            {
                DatabaseRequests++;
                CancelOnDownload?.Cancel();
                token.ThrowIfCancellationRequested();
                if (url.Host == "opra.roonlabs.net")
                    result = MirrorBody;
                else if (url.Host == "raw.githubusercontent.com" && url.AbsolutePath.Contains("/" + Revision + "/"))
                {
                    RawRequests++;
                    result = RawBody;
                }
                else throw new InvalidOperationException($"Unexpected OPRA request {url}.");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(result) });
        }
    }
}
