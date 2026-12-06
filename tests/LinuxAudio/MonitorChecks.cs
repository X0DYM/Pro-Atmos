using System.Text;
using System.Text.Json;
using ProAtmos.Platform.Linux;

internal static class MonitorChecks
{
    internal static void Run()
    {
        var state = new OutputChanges();
        const string sink = """
            [{"id":42,"type":"PipeWire:Interface:Node","info":{"state":"running","props":{
            "media.class":"Audio/Sink","node.name":"bluez_output.demo","api.bluez5.codec":"aac"},
            "params":{"Format":[{"rate":48000,"channels":2,"position":["FL","FR"]}]}}}]
            """;
        const string client = """
            [{"id":73,"type":"PipeWire:Interface:Client","info":{"props":{"application.name":"pw-dump"}}}]
            """;
        const string metadata = """
            [{"id":55,"type":"PipeWire:Interface:Metadata","props":{"metadata.name":"default"},"metadata":[
            {"subject":0,"key":"default.audio.sink","value":{"name":"bluez_output.demo"}}]}]
            """;
        Check(sink, true);
        Check(sink.Replace("running", "idle"), false);
        Check(sink.Replace("running", "error"), true);
        var codec = sink.Replace("aac", "sbc");
        Check(codec, true);
        Check(codec, false);
        Check(codec.Replace("48000", "44100"), true);
        Check(client, false);
        Check("""[{"id":73,"info":null}]""", false);
        Check(metadata, true);
        Check(metadata, false);
        Check(metadata.Replace("bluez_output.demo", "usb_output.demo"), true);
        Check("""[{"id":55,"info":null}]""", true);
        Check("""[{"id":42,"info":null}]""", true);
        Check("""[{"id":42,"info":null}]""", false);
        Check(sink, true);
        FramingAsync().GetAwaiter().GetResult();

        void Check(string json, bool expectedChange)
        {
            using var document = JsonDocument.Parse(json);
            if (state.Update(document.RootElement) != expectedChange)
                throw new InvalidOperationException($"Unexpected output change notification for {json}");
        }
    }

    private static async Task FramingAsync()
    {
        const string exportedControls = """
            [
              {
                "id": 42,
                "type": "PipeWire:Interface:Node",
                "info": {
                  "props": {"media.class":"Audio/Sink","node.name":"test"},
                  "params": {
                    "PropInfo": [
                      {"type": "": true}
                    ],
                    "Format": []
                  }
                }
              }
            ]
            """;
        const string removed = """[{"id":42,"info":null}]""";
        var frames = Encoding.UTF8.GetBytes(exportedControls + "\n\n" + removed + "\n");
        var changes = new OutputChanges();
        using var input = new MemoryStream(frames);
        int observations = 0;
        await foreach (string frame in OutputMonitor.ReadFramesAsync(input, default))
        {
            using var document = PipeWireSnapshot.ParseDocument(frame);
            if (!changes.Update(document.RootElement))
                throw new InvalidOperationException("Lost PipeWire output update after an invalid PropInfo value.");
            observations++;
        }
        if (observations != 2) throw new InvalidOperationException("Incorrect PipeWire frame boundaries.");

        using var longLine = new MemoryStream(Encoding.UTF8.GetBytes(new string(' ', 512)));
        try
        {
            await foreach (var _ in OutputMonitor.ReadFramesAsync(longLine, default, maxCharacters: 128)) { }
            throw new InvalidOperationException("Missing PipeWire monitor frame size limit.");
        }
        catch (JsonException) { }
    }
}
