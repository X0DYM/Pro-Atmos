using System.Security.Cryptography;
using System.Text;
using ProAtmos.Direct;

internal static class SetupConfigChecks
{
    private const string Owner = "S-1-5-21-555-555-555-1001";
    private const string Guest = "S-1-5-21-555-555-555-1002";
    private static readonly Dictionary<string, string> Empty = new()
    {
        ["config.txt"] = Convert.ToHexString(SHA256.HashData([]))
    };

    internal static void Run()
    {
        WithDirectory(FreshProfile);
        WithDirectory(ForeignProfile);
        WithDirectory(ModifiedRoom);
        WithDirectory(ModifiedProfile);
        WithDirectory(InterruptedRoom);
        Console.WriteLine("PASS removal: fresh rollback, interrupted retry and shared configuration.");
    }

    private static void FreshProfile(string directory)
    {
        Populate(directory);
        Require(DirectWindowsEffect.RemoveOwnedProfiles(directory, Owner));
        Require(DirectWindowsEffect.RestoreFreshConfigDirectory(directory, Empty));
        Require(Directory.EnumerateFileSystemEntries(directory).SequenceEqual([Path.Combine(directory, "config.txt")]));
        Require(new FileInfo(Path.Combine(directory, "config.txt")).Length == 0);
        Require(DirectWindowsEffect.RestoreFreshConfigDirectory(directory, Empty));
    }

    private static void ForeignProfile(string directory)
    {
        Populate(directory);
        var foreign = Guid.NewGuid();
        var legacy = Guid.NewGuid();
        DirectWindowsEffect.UpdateConfig(directory, foreign, 48000, new(Spatial: false), 3, ownerSid: Guest);
        DirectWindowsEffect.UpdateConfig(directory, legacy, 48000, new(Spatial: false), 3);
        Require(DirectWindowsEffect.RemoveOwnedProfiles(directory, Owner));
        var snapshot = Inventory(directory);
        string applied = File.ReadAllText(Path.Combine(directory, "pro-atmos-effect.txt"));
        Require(applied.Contains(foreign.ToString()) && applied.Contains(legacy.ToString()) && !applied.Contains(Owner));
        Require(!DirectWindowsEffect.RestoreFreshConfigDirectory(directory, Empty));
        Require(snapshot.SequenceEqual(Inventory(directory)));
    }

    private static void ModifiedRoom(string directory)
    {
        Populate(directory);
        Require(DirectWindowsEffect.RemoveOwnedProfiles(directory, Owner));
        string room = Path.Combine(directory, HeadphoneApoProfile.AssetDirectory(48000, RoomStyle.Natural, false));
        var wave = Directory.EnumerateFiles(room, "*.wav").First();
        using (var file = new FileStream(wave, FileMode.Open, FileAccess.ReadWrite))
        {
            file.Position = 80;
            int current = file.ReadByte();
            file.Position = 80;
            file.WriteByte((byte)(current ^ 1));
        }
        var snapshot = Inventory(directory);
        Require(!DirectWindowsEffect.RestoreFreshConfigDirectory(directory, Empty));
        Require(snapshot.SequenceEqual(Inventory(directory)));
    }

    private static void ModifiedProfile(string directory)
    {
        Populate(directory);
        File.AppendAllText(Path.Combine(directory, "pro-atmos-effect.txt"), "Preamp: -1 dB\r\n", Encoding.UTF8);
        var snapshot = Inventory(directory);
        Require(!DirectWindowsEffect.RemoveOwnedProfiles(directory, Owner));
        Require(snapshot.SequenceEqual(Inventory(directory)));
    }

    private static void InterruptedRoom(string directory)
    {
        Populate(directory);
        Require(DirectWindowsEffect.RemoveOwnedProfiles(directory, Owner));
        File.WriteAllBytes(Path.Combine(directory, "config.txt"), []);
        string room = Path.Combine(directory, HeadphoneApoProfile.AssetDirectory(48000, RoomStyle.Natural, false));
        File.Delete(Directory.EnumerateFiles(room, "*.wav").First());
        Require(DirectWindowsEffect.RestoreFreshConfigDirectory(directory, Empty));
        Require(Directory.EnumerateFileSystemEntries(directory).Count() == 1);
    }

    private static void Populate(string directory)
    {
        File.WriteAllBytes(Path.Combine(directory, "config.txt"), []);
        DirectWindowsEffect.UpdateConfig(directory, Guid.NewGuid(), 48000, new(Spatial: true), 3, ownerSid: Owner);
    }

    private static string[] Inventory(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(directory, path) + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
        .ToArray();

    private static void WithDirectory(Action<string> test)
    {
        var temporary = Directory.CreateTempSubdirectory("pro-atmos-cleanup-");
        try { test(temporary.FullName); }
        finally { temporary.Delete(recursive: true); }
    }

    private static void Require(bool expected)
    {
        if (!expected)
            throw new InvalidDataException("Проверка безопасного удаления конфигурации не пройдена.");
    }
}
