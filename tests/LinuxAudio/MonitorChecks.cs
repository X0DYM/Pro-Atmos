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
        const string output = """
            [{"id":62,"type":"PipeWire:Interface:Node","info":{"props":{
            "media.class":"Stream/Output/Audio","node.name":"pro-atmos.output","pro-atmos.owned":true}}}]
            """;
        const string link = """
            [{"id":77,"type":"PipeWire:Interface:Link","info":{"state":"paused","output-node-id":62,"input-node-id":42}}]
            """;
        Check(output, true);
        Check(link.Replace("62", "99"), false);
        Check(link, true);
        Check(link, false);
        Check(link.Replace("paused", "active"), true);
        Check("""[{"id":77,"info":null}]""", true);
        Check("""[{"id":77,"info":null}]""", false);
        const string card = """
            [{"id":34,"type":"PipeWire:Interface:Device","info":{"props":{"media.class":"Audio/Device"},
            "params":{"Route":[{"index":1,"device":0,"direction":"Output","name":"speaker","description":"Speakers",
              "props":{"channelVolumes":[0.5,0.5]}}]}}}]
            """;
        Check(card, true);
        Check(card.Replace("0.5", "0.4"), false);
        Check(card.Replace("speaker", "jack").Replace("Speakers", "Headphones"), true);
        var wired = sink.Replace("bluez_output.demo", "alsa_output.demo")
            .Replace("\"api.bluez5.codec\":\"aac\"", "\"device.id\":34,\"card.profile.device\":0");
        string? SelectedRoute(string source) => PipeWireSnapshot.Parse(source.TrimEnd(']') + "," + wired.TrimStart('['))
            .Outputs["alsa_output.demo"].Device.Detail;
        if (SelectedRoute(card)?.Contains("Speakers") != true ||
            SelectedRoute(card.Replace("Output", "Input"))?.Contains("Speakers") == true ||
            SelectedRoute(card.Replace("Route", "EnumRoute"))?.Contains("Speakers") == true ||
            SelectedRoute(card.Replace("\"device\":0", "\"device\":1"))?.Contains("Speakers") == true ||
            SelectedRoute(card.Replace("\"Route\":[",
                "\"Route\":[{\"device\":0,\"direction\":\"Output\",\"name\":\"jack\",\"index\":2},"))?.Contains("Speakers") == true)
            throw new InvalidOperationException("The selected port must match the active output route and card profile device.");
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
