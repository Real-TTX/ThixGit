using System.Globalization;
using System.Text;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The conflict editor's model (docs/API.md §2): splits a file with conflict markers into common blocks and regions (diff3 style with
/// "||||||| base" and plain merge style), composes the file again from a choice per region and saves the solved file (write + git add).
/// Markers are recognised line by line with exactly the marker size (git's default seven characters, or the file's conflict-marker-size
/// attribute – LoadAsync asks git check-attr), so marker-like text inside a region – a "&lt;&lt;&lt;&lt;&lt;&lt;&lt;" in "ours", a "=======" in
/// "theirs" – stays text. A region without its end marker is no region: its
/// lines stay common text. The file's line ending and a missing newline at the end survive; LoadAsync/SaveResolvedAsync keep a UTF-8 byte
/// order mark and Latin-1 files.
/// </summary>
public static class ConflictService
{
    /// <summary>git's default marker size (attribute conflict-marker-size).</summary>
    public const int DefaultMarkerSize = 7;

    public static ConflictFile Parse(string text) => Parse(text, DefaultMarkerSize);

    /// <summary>The file split with markers of <paramref name="markerSize"/> characters (the conflict-marker-size attribute; at least 7).</summary>
    public static ConflictFile Parse(string text, int markerSize)
    {
        ArgumentNullException.ThrowIfNull(text);
        markerSize = Math.Max(DefaultMarkerSize, markerSize);
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var endsWithLineEnding = text.Length == 0 || text.EndsWith('\n');
        var lines = SplitLines(text, lineEnding == "\r\n");

        var blocks = new List<ConflictBlock>();
        var common = new List<string>();
        var index = 0;
        while (index < lines.Count)
        {
            if (!IsMarker(lines[index], '<', markerSize) || TryReadRegion(lines, index, markerSize, out var region, out var next) is false)
            {
                common.Add(lines[index]);
                index++;
                continue;
            }

            if (common.Count > 0)
            {
                blocks.Add(new CommonBlock(common));
                common = [];
            }

            blocks.Add(region!);
            index = next;
        }

        if (common.Count > 0)
        {
            blocks.Add(new CommonBlock(common));
        }

        return new ConflictFile(blocks, lineEnding) { EndsWithLineEnding = endsWithLineEnding, MarkerSize = markerSize };
    }

    /// <summary>
    /// The file with one choice per region (in order; <see cref="ConflictChoice.Unresolved"/> keeps the region with its markers).
    /// BusinessException when the count does not match or a region without a base is to take the base.
    /// </summary>
    public static string Compose(ConflictFile file, IReadOnlyList<ConflictChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(choices);
        var regions = file.Regions;
        if (choices.Count != regions.Count)
        {
            throw new BusinessException(F("Für jeden der {0} Konflikte braucht es eine Wahl.", "Each of the {0} conflicts needs a choice.", regions.Count), "choices");
        }

        var lines = new List<string>();
        var regionIndex = 0;
        foreach (var block in file.Blocks)
        {
            if (block is CommonBlock common)
            {
                lines.AddRange(common.Lines);
                continue;
            }

            if (block is ConflictRegion region)
            {
                lines.AddRange(Resolve(region, choices[regionIndex], file.MarkerSize));
                regionIndex++;
            }
        }

        if (lines.Count == 0)
        {
            return "";
        }

        var text = string.Join(file.LineEnding, lines);
        return file.EndsWithLineEnding ? text + file.LineEnding : text;
    }

    /// <summary>
    /// True when the text still has a complete conflict region (the editor warns before saving it) – with markers of any size from seven up,
    /// so a file whose conflict-marker-size is larger is caught as well.
    /// </summary>
    public static bool HasConflictMarkers(string text)
    {
        text ??= "";
        var sizes = text.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.StartsWith(new string('<', DefaultMarkerSize), StringComparison.Ordinal))
            .Select(line => line.TakeWhile(character => character == '<').Count())
            .Distinct();
        return sizes.Any(size => Parse(text, size).Blocks.Any(block => block is ConflictRegion));
    }

    /// <summary>The conflicted working file of <paramref name="path"/> (repo-relative), parsed.</summary>
    public static async Task<ConflictFile> LoadAsync(string root, string path, CancellationToken cancellationToken = default)
    {
        var file = WorkingFile(root, path);
        if (!File.Exists(file))
        {
            throw new BusinessException(F("Die Datei „{0}“ gibt es im Arbeitsverzeichnis nicht.", "The file “{0}” does not exist in the working tree.", path), "path");
        }

        var bytes = await File.ReadAllBytesAsync(file, cancellationToken);
        return Parse(Decode(bytes).Text, await MarkerSizeAsync(root, path, cancellationToken));
    }

    /// <summary>Writes the solved text (in the file's encoding, with its byte order mark) and marks the file solved (git add).</summary>
    public static async Task SaveResolvedAsync(string root, string path, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var file = WorkingFile(root, path);
        var encoding = File.Exists(file) ? Decode(await File.ReadAllBytesAsync(file, cancellationToken)).Encoding : new UTF8Encoding(false);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, text, encoding, cancellationToken);
        await GitService.MarkResolvedAsync(root, path.Replace('\\', '/'), cancellationToken);
    }

    /// <summary>The conflict-marker-size attribute of the path (.gitattributes), else <see cref="DefaultMarkerSize"/>.</summary>
    public static async Task<int> MarkerSizeAsync(string root, string path, CancellationToken cancellationToken = default)
    {
        var result = await GitCli.RunAsync(root, ["check-attr", "-z", "conflict-marker-size", "--", path.Replace('\\', '/')],
            new GitRunOptions { IsRead = true, Check = false, LiteralPathspecs = true }, cancellationToken);
        var fields = result.Succeeded ? result.Output.Split('\0') : [];
        return fields.Length >= 3 && int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size >= DefaultMarkerSize
            ? size
            : DefaultMarkerSize;
    }

    // ---- parsing ---------------------------------------------------------------------------------------------------

    private static List<string> SplitLines(string text, bool stripCarriageReturns)
    {
        var lines = text.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (stripCarriageReturns)
        {
            for (var index = 0; index < lines.Count; index++)
            {
                if (lines[index].EndsWith('\r'))
                {
                    lines[index] = lines[index][..^1];
                }
            }
        }

        return lines;
    }

    /// <summary>A region from the "&lt;&lt;&lt;&lt;&lt;&lt;&lt;" line at <paramref name="start"/> to its "&gt;&gt;&gt;&gt;&gt;&gt;&gt;" line; false when it never ends.</summary>
    private static bool TryReadRegion(List<string> lines, int start, int markerSize, out ConflictRegion? region, out int next)
    {
        region = null;
        next = start;
        var oursLabel = Label(lines[start], markerSize);
        var ours = new List<string>();
        List<string>? baseLines = null;
        var baseLabel = "";
        var theirs = new List<string>();
        var part = 0; // 0 ours, 1 base, 2 theirs
        for (var index = start + 1; index < lines.Count; index++)
        {
            var line = lines[index];
            if (part == 0 && IsMarker(line, '|', markerSize))
            {
                part = 1;
                baseLines = [];
                baseLabel = Label(line, markerSize);
                continue;
            }

            if (part < 2 && IsSeparator(line, markerSize))
            {
                part = 2;
                continue;
            }

            if (part == 2 && IsMarker(line, '>', markerSize))
            {
                region = new ConflictRegion(ours, baseLines, theirs, oursLabel, Label(line, markerSize)) { BaseLabel = baseLabel };
                next = index + 1;
                return true;
            }

            (part switch { 0 => ours, 1 => baseLines!, _ => theirs }).Add(line);
        }

        return false;
    }

    /// <summary><paramref name="size"/> times <paramref name="character"/>, then the end of the line or a space and the label (more is text).</summary>
    private static bool IsMarker(string line, char character, int size)
    {
        if (line.Length < size)
        {
            return false;
        }

        for (var index = 0; index < size; index++)
        {
            if (line[index] != character)
            {
                return false;
            }
        }

        return line.Length == size || line[size] == ' ';
    }

    private static bool IsSeparator(string line, int size) => line.TrimEnd() == new string('=', size);

    private static string Label(string markerLine, int size) => markerLine.Length > size + 1 ? markerLine[(size + 1)..] : "";

    // ---- composing -------------------------------------------------------------------------------------------------

    private static IEnumerable<string> Resolve(ConflictRegion region, ConflictChoice choice, int markerSize) => choice switch
    {
        ConflictChoice.Ours => region.Ours,
        ConflictChoice.Theirs => region.Theirs,
        ConflictChoice.OursThenTheirs => region.Ours.Concat(region.Theirs),
        ConflictChoice.TheirsThenOurs => region.Theirs.Concat(region.Ours),
        ConflictChoice.Base => region.Base ?? throw new BusinessException(T("Für diesen Konflikt gibt es keinen gemeinsamen Ausgangsstand.", "This conflict has no common base."), "choices"),
        _ => WithMarkers(region, markerSize),
    };

    private static IEnumerable<string> WithMarkers(ConflictRegion region, int size)
    {
        yield return Marker('<', region.OursLabel, size);
        foreach (var line in region.Ours)
        {
            yield return line;
        }

        if (region.Base is { } baseLines)
        {
            yield return Marker('|', region.BaseLabel, size);
            foreach (var line in baseLines)
            {
                yield return line;
            }
        }

        yield return new string('=', size);
        foreach (var line in region.Theirs)
        {
            yield return line;
        }

        yield return Marker('>', region.TheirsLabel, size);
    }

    private static string Marker(char character, string label, int size) =>
        new string(character, size) + (label.Length > 0 ? " " + label : "");

    // ---- files -----------------------------------------------------------------------------------------------------

    private static string WorkingFile(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            throw new BusinessException(T("Den Ordner des Repositories gibt es nicht.", "The repository's folder does not exist."), "root");
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            throw new BusinessException(T("Bitte wähle eine Datei.", "Please choose a file."), "path");
        }

        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(fullRoot, path.Replace('\\', '/')));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!file.StartsWith(fullRoot, comparison))
        {
            throw new BusinessException(T("Die Datei liegt nicht im Repository.", "The file is not inside the repository."), "path");
        }

        return file;
    }

    /// <summary>UTF-8 (with or without byte order mark) when the bytes are valid UTF-8, else Latin-1 – so saving changes nothing else.</summary>
    private static (string Text, Encoding Encoding) Decode(byte[] bytes)
    {
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var strict = new UTF8Encoding(hasBom, throwOnInvalidBytes: true);
        try
        {
            var text = strict.GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
            return (text, new UTF8Encoding(hasBom));
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(bytes), Encoding.Latin1);
        }
    }
}
