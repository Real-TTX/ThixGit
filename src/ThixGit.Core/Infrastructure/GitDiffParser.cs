using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Reads a unified diff of git (diff --no-color --no-ext-diff) into <see cref="FileDiff"/>s: header (kind, modes, renames, binary), hunks with
/// line numbers, "\ No newline at end of file", '\r' of CRLF files kept apart from the text, and the raw header up to the first @@ for partial
/// patches. Big diffs (<see cref="MaxBytes"/>, <see cref="MaxLines"/>) are not parsed: IsTooLarge.
/// </summary>
public static partial class GitDiffParser
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxLines = 20_000;

    /// <summary>Decodes git's diff output: UTF-8 when valid, else Latin-1 (every byte kept).</summary>
    public static (string Text, string Encoding) Decode(byte[] bytes)
    {
        try
        {
            return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes), "utf-8");
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(bytes), "latin1");
        }
    }

    public static IReadOnlyList<FileDiff> Parse(byte[] output)
    {
        var (text, encoding) = Decode(output);
        var tooLarge = output.Length > MaxBytes;
        return Parse(text, encoding, tooLarge);
    }

    public static IReadOnlyList<FileDiff> Parse(string output, string encoding = "utf-8", bool tooLarge = false)
    {
        var lines = output.Split('\n');
        if (!tooLarge && lines.Length > MaxLines + 50)
        {
            tooLarge = true;
        }

        var files = new List<FileDiff>();
        var index = 0;
        while (index < lines.Length)
        {
            if (!lines[index].StartsWith("diff --git ", StringComparison.Ordinal) && !lines[index].StartsWith("diff --cc ", StringComparison.Ordinal))
            {
                index++;
                continue;
            }

            files.Add(ParseFile(lines, ref index, encoding, tooLarge));
        }

        return files;
    }

    private static FileDiff ParseFile(string[] lines, ref int index, string encoding, bool tooLarge)
    {
        var header = new StringBuilder();
        var raw = lines[index].TrimEnd('\r');
        header.Append(raw).Append('\n');
        var first = HeaderText(raw, encoding);
        index++;
        var kind = FileChangeKind.Modified;
        string? path = null, oldPath = null, minusPath = null, plusPath = null, oldMode = null, newMode = null;
        var binary = false;

        while (index < lines.Length && !lines[index].StartsWith("@@", StringComparison.Ordinal) && !lines[index].StartsWith("diff --git ", StringComparison.Ordinal)
               && !lines[index].StartsWith("diff --cc ", StringComparison.Ordinal))
        {
            var rawLine = lines[index].TrimEnd('\r');
            index++;
            if (rawLine.Length == 0)
            {
                continue;
            }

            header.Append(rawLine).Append('\n'); // as read: GitPatchBuilder.Encode turns it back into git's bytes
            var line = HeaderText(rawLine, encoding);
            if (TryValue(line, "new file mode ", out var value))
            {
                kind = FileChangeKind.Added;
                newMode = value;
            }
            else if (TryValue(line, "deleted file mode ", out value))
            {
                kind = FileChangeKind.Deleted;
                oldMode = value;
            }
            else if (TryValue(line, "old mode ", out value))
            {
                oldMode = value;
            }
            else if (TryValue(line, "new mode ", out value))
            {
                newMode = value;
                if (oldMode is not null && TypeOf(oldMode) != TypeOf(value))
                {
                    kind = FileChangeKind.TypeChanged;
                }
            }
            else if (TryValue(line, "rename from ", out value))
            {
                kind = FileChangeKind.Renamed;
                oldPath = Unquote(value);
            }
            else if (TryValue(line, "rename to ", out value))
            {
                kind = FileChangeKind.Renamed;
                path = Unquote(value);
            }
            else if (TryValue(line, "copy from ", out value))
            {
                kind = FileChangeKind.Copied;
                oldPath = Unquote(value);
            }
            else if (TryValue(line, "copy to ", out value))
            {
                kind = FileChangeKind.Copied;
                path = Unquote(value);
            }
            else if (TryValue(line, "index ", out value))
            {
                var space = value.IndexOf(' ');
                if (space > 0)
                {
                    oldMode ??= value[(space + 1)..];
                    newMode ??= value[(space + 1)..];
                }
            }
            else if (TryValue(line, "--- ", out value))
            {
                minusPath = StripPrefix(Unquote(value));
            }
            else if (TryValue(line, "+++ ", out value))
            {
                plusPath = StripPrefix(Unquote(value));
            }
            else if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line == "GIT binary patch")
            {
                binary = true;
            }
        }

        path ??= plusPath ?? minusPath ?? PathFromDiffLine(first);
        if (kind == FileChangeKind.Deleted)
        {
            path = minusPath ?? path;
        }

        var hunks = new List<DiffHunk>();
        var countedLines = 0;
        while (index < lines.Length && lines[index].StartsWith("@@", StringComparison.Ordinal))
        {
            var hunk = ParseHunk(lines, ref index, keep: !tooLarge, out var lineCount);
            countedLines += lineCount;
            if (!tooLarge)
            {
                hunks.Add(hunk);
            }
        }

        if (countedLines > MaxLines)
        {
            tooLarge = true;
            hunks.Clear();
        }

        return new FileDiff
        {
            Path = path ?? "",
            OldPath = kind is FileChangeKind.Renamed or FileChangeKind.Copied ? oldPath ?? minusPath : null,
            Kind = kind,
            IsBinary = binary,
            IsTooLarge = tooLarge,
            OldMode = kind == FileChangeKind.Added ? null : oldMode,
            NewMode = kind == FileChangeKind.Deleted ? null : newMode,
            Hunks = hunks,
            RawPatchHeader = header.ToString(),
            TextEncoding = encoding,
        };
    }

    private static DiffHunk ParseHunk(string[] lines, ref int index, bool keep, out int lineCount)
    {
        var headerLine = lines[index].TrimEnd('\r');
        index++;
        var match = HunkHeader().Match(headerLine);
        var oldStart = match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var oldCount = match.Success && match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
        var newStart = match.Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
        var newCount = match.Success && match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : 1;

        var result = new List<DiffLine>();
        var oldNumber = oldStart;
        var newNumber = newStart;
        var count = 0;
        while (index < lines.Length)
        {
            var raw = lines[index];
            if (raw.Length == 0 || raw[0] is not (' ' or '+' or '-' or '\\'))
            {
                break;
            }

            index++;
            count++;
            if (!keep)
            {
                continue;
            }

            var hasCarriageReturn = raw.EndsWith('\r');
            var text = hasCarriageReturn ? raw[1..^1] : raw[1..];
            switch (raw[0])
            {
                case ' ':
                    result.Add(new DiffLine(DiffLineKind.Context, text, oldNumber++, newNumber++) { HasCarriageReturn = hasCarriageReturn });
                    break;
                case '+':
                    result.Add(new DiffLine(DiffLineKind.Added, text, null, newNumber++) { HasCarriageReturn = hasCarriageReturn });
                    break;
                case '-':
                    result.Add(new DiffLine(DiffLineKind.Removed, text, oldNumber++, null) { HasCarriageReturn = hasCarriageReturn });
                    break;
                default:
                    result.Add(new DiffLine(DiffLineKind.NoNewlineAtEnd, raw.TrimEnd('\r'), null, null));
                    break;
            }
        }

        lineCount = count;
        return new DiffHunk(oldStart, oldCount, newStart, newCount, headerLine, result);
    }

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkHeader();

    private static bool TryValue(string line, string prefix, out string value)
    {
        if (line.StartsWith(prefix, StringComparison.Ordinal))
        {
            value = line[prefix.Length..];
            return true;
        }

        value = "";
        return false;
    }

    private static string TypeOf(string mode) => mode.Length >= 3 ? mode[..^3] : mode;

    /// <summary>
    /// A header line for reading the paths: git writes paths in UTF-8 even when the content is no UTF-8. When the whole output had to be read
    /// as Latin-1 (every byte one character), a header line that is valid UTF-8 is read again as UTF-8, so "Übersicht.txt" stays itself.
    /// </summary>
    private static string HeaderText(string line, string encoding)
    {
        if (encoding != "latin1" || line.All(character => character < 0x80))
        {
            return line;
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(Encoding.Latin1.GetBytes(line));
        }
        catch (DecoderFallbackException)
        {
            return line;
        }
    }

    /// <summary>"a/x/y" → "x/y"; "/dev/null" → null.</summary>
    private static string? StripPrefix(string value)
    {
        var path = value.TrimEnd('\t');
        if (path == "/dev/null")
        {
            return null;
        }

        return path.Length > 2 && path[1] == '/' && path[0] is 'a' or 'b' or 'i' or 'w' or 'c' or 'o' ? path[2..] : path;
    }

    /// <summary>"diff --git a/x b/x" → "x" (the two halves are equal when there is no rename).</summary>
    private static string? PathFromDiffLine(string line)
    {
        var rest = line.StartsWith("diff --git ", StringComparison.Ordinal) ? line["diff --git ".Length..] : line["diff --cc ".Length..];
        if (rest.StartsWith('"'))
        {
            var end = ClosingQuote(rest);
            return end > 0 ? StripPrefix(Unquote(rest[..(end + 1)])) : null;
        }

        if (!line.StartsWith("diff --git ", StringComparison.Ordinal))
        {
            return rest;
        }

        // "a/<p> b/<p>": the middle " b/" splits two equal halves
        var length = (rest.Length - 1) / 2;
        if (rest.Length % 2 == 1 && rest[length] == ' ' && rest[..length][2..] == rest[(length + 1)..][2..])
        {
            return rest[2..length];
        }

        var split = rest.IndexOf(" b/", StringComparison.Ordinal);
        return split > 0 ? rest[(split + 3)..] : rest;
    }

    private static int ClosingQuote(string text)
    {
        for (var index = 1; index < text.Length; index++)
        {
            if (text[index] == '\\')
            {
                index++;
                continue;
            }

            if (text[index] == '"')
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>A path git quoted C-style ("\"a/tab\\there\"", octal bytes for non-ASCII when quotepath is on) → the path.</summary>
    public static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
        {
            return value;
        }

        var bytes = new List<byte>();
        var inner = value[1..^1];
        for (var index = 0; index < inner.Length; index++)
        {
            var character = inner[index];
            if (character != '\\' || index + 1 >= inner.Length)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(character.ToString()));
                continue;
            }

            var next = inner[++index];
            if (next is >= '0' and <= '7' && index + 2 < inner.Length)
            {
                bytes.Add(Convert.ToByte(inner.Substring(index, 3), 8));
                index += 2;
                continue;
            }

            bytes.Add(next switch
            {
                'n' => (byte)'\n',
                't' => (byte)'\t',
                'r' => (byte)'\r',
                'a' => 7,
                'b' => 8,
                'f' => 12,
                'v' => 11,
                _ => (byte)next,
            });
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
