using ProAtmos.Audio;

internal static class PlaybackSelectionChecks
{
    internal static void Run()
    {
        var firstPair = new AudioEndpoint("interface-1-2", "Interface", "stereo", 2);
        var secondPair = new AudioEndpoint("interface-3-4", "Interface", "stereo", 2);
        var virtualOutput = new AudioEndpoint("virtual", "Virtual Audio", "", 0);
        AudioEndpoint[] outputs = [firstPair, secondPair, virtualOutput];

        Check(outputs, null, secondPair.Id, secondPair);
        Check(outputs, null, null, firstPair);
        Check([], null, null, null);
        Check(outputs, virtualOutput.Id, firstPair.Id, virtualOutput);
        Check([firstPair, virtualOutput], secondPair.Id, firstPair.Id, null);
        Check([], secondPair.Id, null, null);
        Check(outputs, secondPair.Id, virtualOutput.Id, secondPair);
        Check(outputs, "reinstalled-interface", firstPair.Id, null);
        Console.WriteLine("PASS output selection preserves endpoint identity across default changes and reconnection.");
    }

    private static void Check(AudioEndpoint[] devices, string? preferred, string? systemDefault, AudioEndpoint? expected)
    {
        if (PlaybackDevices.FindSelection(devices, preferred, systemDefault) != expected)
            throw new InvalidOperationException("The selected render endpoint differs from the requested route.");
    }
}
