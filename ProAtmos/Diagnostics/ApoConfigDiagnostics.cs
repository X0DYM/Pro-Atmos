using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Diagnostics;

internal static partial class ApoConfigDiagnostics
{
    private const int FileLimit = 64;
    private const int FileSizeLimit = 256 * 1024;
    private const int CommandLimit = 32;
    private const string RootFile = "config.txt";
    private const string ManagedFile = "pro-atmos-effect.txt";
    private static readonly HashSet<string> OtherSoundCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "Delay", "Copy", "Convolution", "VSTPlugin", "LoudnessCorrection"
    };

    internal sealed record Directive(string File, int Line, string Command);
    internal sealed record Inspection(IReadOnlyList<Directive> Directives, IReadOnlyList<string> Unreadable,
        bool Truncated);

    internal static string Describe()
    {
        try
        {
            if (DirectWindowsEffect.InstallDirectory() is { } install)
                return Describe(Inspect(DirectWindowsEffect.ConfigDirectory(install)));
        }
        catch (Exception error) when (IsReadError(error)) { }
        return Text("Windows.ApoConfigUnavailable");
    }

    internal static string Describe(Inspection inspection)
    {
        if (inspection.Directives.Count == 0 && inspection.Unreadable.Count == 0 && !inspection.Truncated)
            return Text("Windows.ApoNoOtherEffects");

        var description = new StringBuilder(Text("Windows.ApoExternalTitle"));
        foreach (var directive in inspection.Directives)
            description.AppendLine().Append(Text("Windows.ApoDirective", directive.File, directive.Line, directive.Command));
        foreach (var source in inspection.Unreadable)
            description.AppendLine().Append(Text("Windows.ApoIncludeUnavailable", source));
        if (inspection.Truncated)
            description.AppendLine().Append(Text("Windows.ApoLimitedInspection"));
        return description.ToString();
    }

    internal static Inspection Inspect(string directory)
    {
        var directives = new List<Directive>();
        var unreadable = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool truncated = false;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string managed = Path.Combine(root, ManagedFile);
        InspectFile(Path.Combine(root, RootFile), RootFile);
        return new(directives, unreadable, truncated);

        void InspectFile(string file, string display)
        {
            if (string.Equals(file, managed, StringComparison.OrdinalIgnoreCase) || visited.Contains(file))
                return;
            if (visited.Count >= FileLimit || directives.Count >= CommandLimit)
            {
                truncated = true;
                return;
            }
            visited.Add(file);
            try
            {
                if (!LocalRegularFile(file))
                {
                    AddUnreadable(display);
                    return;
                }
                using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long length = input.Length;
                if (length > FileSizeLimit)
                {
                    AddUnreadable(display);
                    return;
                }
                var bytes = new byte[(int)length];
                input.ReadExactly(bytes);
                using var reader = new StreamReader(new MemoryStream(bytes, false));
                for (int lineNumber = 1; reader.ReadLine() is { } line; ++lineNumber)
                {
                    int separator = line.IndexOf(':');
                    if (separator <= 0)
                        continue;
                    string command = line[..separator].Trim();
                    string value = line[(separator + 1)..].Trim();
                    if (command.Equals("Include", StringComparison.OrdinalIgnoreCase))
                    {
                        ReadInclude(file, display, lineNumber, value);
                        continue;
                    }
                    if (ChangesSound(command, value))
                    {
                        if (directives.Count >= CommandLimit)
                        {
                            truncated = true;
                            return;
                        }
                        directives.Add(new(display, lineNumber, Summarize(command, value)));
                    }
                }
            }
            catch (Exception error) when (IsReadError(error)) { AddUnreadable(display); }
        }

        void ReadInclude(string file, string display, int line, string value)
        {
            string source = $"{display}:{line.ToString(CultureInfo.InvariantCulture)}";
            try
            {
                if (value.Length == 0)
                {
                    AddUnreadable(source);
                    return;
                }
                string path = Path.GetFullPath(value, Path.GetDirectoryName(file)!);
                string relative = Path.GetRelativePath(root, path);
                if (Path.IsPathRooted(relative) || relative == ".." ||
                    relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || relative.Contains(':'))
                {
                    AddUnreadable(source);
                    return;
                }
                InspectFile(path, relative);
            }
            catch (Exception error) when (IsReadError(error)) { AddUnreadable(source); }
        }

        void AddUnreadable(string display)
        {
            if (unreadable.Count < CommandLimit)
                unreadable.Add(display);
            else
                truncated = true;
        }
    }

    private static bool LocalRegularFile(string path)
    {
        string? volume = Path.GetPathRoot(path);
        if (volume is not { Length: 3 } || volume[1] != ':' || new DriveInfo(volume).DriveType == DriveType.Network)
            return false;
        for (string? item = path; item is not null && item.Length > volume.Length; item = Path.GetDirectoryName(item))
        {
            var attributes = File.GetAttributes(item);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                item == path && (attributes & FileAttributes.Directory) != 0)
                return false;
        }
        return true;
    }

    private static bool ChangesSound(string command, string value)
    {
        if (value.Length == 0)
            return false;
        if (FilterName().IsMatch(command))
            return value.Length > 2 && value.StartsWith("ON", StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(value[2]);
        if (command.Equals("Preamp", StringComparison.OrdinalIgnoreCase))
            return !ZeroPreamp().IsMatch(value);
        if (command.Equals("GraphicEQ", StringComparison.OrdinalIgnoreCase))
            return !FlatGraphicEq().IsMatch(value);
        return OtherSoundCommands.Contains(command);
    }

    private static string Summarize(string command, string value)
    {
        if (command.Equals("Convolution", StringComparison.OrdinalIgnoreCase) ||
            command.Equals("VSTPlugin", StringComparison.OrdinalIgnoreCase))
            return command;
        return $"{command}: {(value.Length <= 160 ? value : value[..160] + "…")}";
    }

    private static bool IsReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException;

    [GeneratedRegex(@"\AFilter(?:\s+\d+)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilterName();

    [GeneratedRegex(@"\A[+-]?0(?:[.,]0+)?\s*dB\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZeroPreamp();

    [GeneratedRegex(@"\A(?:[\d.,]+\s+[+-]?0(?:[.,]0+)?\s*(?:;\s*|\z))+\z", RegexOptions.NonBacktracking)]
    private static partial Regex FlatGraphicEq();
}
