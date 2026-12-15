using System.Text;
using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Builds the patch for partial staging from a <see cref="FileDiff"/> and a selection of hunks or lines (git apply --recount reads it).
/// Forward (stage: index → work tree): an unselected '-' line stays in the file and becomes context, an unselected '+' line is left out.
/// Reverse (unstage with --cached -R, discard with -R): the "new" side must match what is there now, so an unselected '+' line becomes
/// context and an unselected '-' line is left out. A partial patch of a new or deleted file becomes a change of the file (its header is
/// rewritten), a partial patch of a renamed or copied file a change of the new path (only the whole file keeps the rename); hunk starts are
/// recounted so later hunks still fit. "\ No newline at end of file" stays only where its line is still the last of its side.
/// </summary>
public static class GitPatchBuilder
{
    /// <summary>The patch text, or null when the selection holds no change.</summary>
    public static string? Build(FileDiff diff, PatchSelection selection, bool reverse)
    {
        if (diff.IsBinary || diff.IsTooLarge)
        {
            return null;
        }

        var wholeHunks = selection.Hunks.ToHashSet();
        var lines = selection.Lines.ToHashSet();
        var body = new StringBuilder();
        var delta = 0;
        var oldSideHasLines = false;
        var newSideHasLines = false;
        var anyChange = false;
        var everyChangeSelected = true;

        for (var hunkIndex = 0; hunkIndex < diff.Hunks.Count; hunkIndex++)
        {
            var hunk = diff.Hunks[hunkIndex];
            var entries = new List<Entry>();
            var lastEmitted = false;
            for (var lineIndex = 0; lineIndex < hunk.Lines.Count; lineIndex++)
            {
                var line = hunk.Lines[lineIndex];
                var selected = wholeHunks.Contains(hunkIndex) || lines.Contains((hunkIndex, lineIndex));
                if (line.Kind is (DiffLineKind.Removed or DiffLineKind.Added) && !selected)
                {
                    everyChangeSelected = false;
                }

                switch (line.Kind)
                {
                    case DiffLineKind.Context:
                        entries.Add(new Entry(' ', line, lineIndex));
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Removed when selected:
                        entries.Add(new Entry('-', line, lineIndex));
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Added when selected:
                        entries.Add(new Entry('+', line, lineIndex));
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Removed when !reverse:
                    case DiffLineKind.Added when reverse:
                        entries.Add(new Entry(' ', line, lineIndex));
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Removed:
                    case DiffLineKind.Added:
                        lastEmitted = false;
                        break;
                    case DiffLineKind.NoNewlineAtEnd when lastEmitted:
                        entries[^1].NoNewline = true;
                        entries[^1].MarkerIndex = lineIndex;
                        break;
                }
            }

            FixMissingNewlines(entries, hunk);
            int oldCount = 0, newCount = 0;
            var hasChange = false;
            var text = new StringBuilder();
            foreach (var entry in entries)
            {
                text.Append(entry.Prefix).Append(entry.Line.Text).Append(entry.Line.HasCarriageReturn ? "\r\n" : "\n");
                if (entry.NoNewline)
                {
                    text.Append("\\ No newline at end of file\n");
                }

                oldCount += entry.Prefix is ' ' or '-' ? 1 : 0;
                newCount += entry.Prefix is ' ' or '+' ? 1 : 0;
                hasChange |= entry.Prefix != ' ';
            }

            if (!hasChange)
            {
                continue;
            }

            anyChange = true;
            int oldStart, newStart;
            if (reverse)
            {
                newStart = Start(hunk.NewStart, hunk.NewCount, newCount);
                oldStart = Start(Math.Max(0, hunk.NewStart - delta), hunk.NewCount, oldCount);
            }
            else
            {
                oldStart = Start(hunk.OldStart, hunk.OldCount, oldCount);
                newStart = Start(Math.Max(0, hunk.OldStart + delta), hunk.OldCount, newCount);
            }

            delta += newCount - oldCount;
            oldSideHasLines |= oldCount > 0;
            newSideHasLines |= newCount > 0;
            body.Append($"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@\n").Append(text);
        }

        if (!anyChange)
        {
            return null;
        }

        return Header(diff.RawPatchHeader, oldSideHasLines, newSideHasLines, everyChangeSelected) + body;
    }

    /// <summary>The bytes for git apply's standard input, in the encoding the diff was read with.</summary>
    public static byte[] Encode(FileDiff diff, string patch) =>
        diff.TextEncoding == "latin1" ? Encoding.Latin1.GetBytes(patch) : new UTF8Encoding(false).GetBytes(patch);

    /// <summary>
    /// "\ No newline at end of file" says that the line before it is the last line of its side. A partial selection can put more lines of that
    /// side after it – git apply would then glue the two lines together and still report success. Such a line gets its newline on that side:
    /// a context line (an unselected '-' line of a stage) that selected '+' lines follow becomes "-line \ +line" (git's '+' partner of the
    /// line when that comes next, else the line once more); a '-' line (a removal taken back by discard/unstage) that context follows keeps
    /// its newline – unless that context is git's partner of the line (the same text with a newline), then the removal goes.
    /// </summary>
    private static void FixMissingNewlines(List<Entry> entries, DiffHunk hunk)
    {
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (!entry.NoNewline)
            {
                continue;
            }

            var partner = entry.MarkerIndex + 1 < hunk.Lines.Count && hunk.Lines[entry.MarkerIndex + 1] is { Kind: DiffLineKind.Added } next
                          && next.Text == entry.Line.Text && next.HasCarriageReturn == entry.Line.HasCarriageReturn
                ? entry.MarkerIndex + 1
                : -1;
            var later = entries.Skip(index + 1).ToList();
            var moreOld = entry.Prefix is ' ' or '-' && later.Any(other => other.Prefix is ' ' or '-');
            var moreNew = entry.Prefix is ' ' or '+' && later.Any(other => other.Prefix is ' ' or '+');
            if (entry.Prefix == ' ' && moreNew && !moreOld)
            {
                entry.Prefix = '-';
                if (later.FirstOrDefault(other => other.Prefix == '+') is not { } firstAdded || firstAdded.LineIndex != partner)
                {
                    entries.Insert(index + 1, new Entry('+', entry.Line, -1));
                }

                continue;
            }

            if (entry.Prefix == '-' && moreOld)
            {
                if (later.FirstOrDefault(other => other.Prefix == ' ') is { } firstContext && firstContext.LineIndex == partner)
                {
                    entries.RemoveAt(index);
                    index--;
                    continue;
                }

                entry.NoNewline = false;
                continue;
            }

            if (moreOld || moreNew)
            {
                entry.NoNewline = false;
            }
        }
    }

    /// <summary>A hunk start: git writes "-0,0" for an empty side (the line after which), "-1,n" once the side has lines.</summary>
    private static int Start(int original, int originalCount, int count)
    {
        if (originalCount == 0 && count > 0)
        {
            return original + 1;
        }

        if (originalCount > 0 && count == 0)
        {
            return Math.Max(0, original - 1);
        }

        return original;
    }

    /// <summary>
    /// The header for the patch. A new file whose patch now has lines on the old side (some lines stay unselected) is a change of an existing
    /// file; a deleted file whose patch keeps lines on the new side is a change too. A renamed or copied file with only some of its lines
    /// selected becomes a change of the new path – the rename header would take the whole rename along (unstaging one line of a staged
    /// rename would put the old path back).
    /// </summary>
    private static string Header(string rawHeader, bool oldSideHasLines, bool newSideHasLines, bool everyChangeSelected)
    {
        var lines = rawHeader.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        var isNew = lines.Any(line => line.StartsWith("new file mode ", StringComparison.Ordinal)) || lines.Contains("--- /dev/null");
        var isDeleted = lines.Any(line => line.StartsWith("deleted file mode ", StringComparison.Ordinal)) || lines.Contains("+++ /dev/null");
        var isRenameOrCopy = lines.Any(line => line.StartsWith("rename from ", StringComparison.Ordinal) || line.StartsWith("copy from ", StringComparison.Ordinal));
        var plus = lines.FirstOrDefault(line => line.StartsWith("+++ ", StringComparison.Ordinal));
        if (isRenameOrCopy && !everyChangeSelected && plus is not null && plus != "+++ /dev/null")
        {
            var newPath = plus["+++ ".Length..];
            var oldPath = SwapSide(newPath, 'b', 'a');
            return $"diff --git {oldPath} {newPath}\n--- {oldPath}\n{plus}\n";
        }

        var convert = (isNew && oldSideHasLines) || (isDeleted && newSideHasLines);
        if (!convert)
        {
            return string.Join("\n", lines) + "\n";
        }

        var minus = lines.FirstOrDefault(line => line.StartsWith("--- ", StringComparison.Ordinal));
        var result = new List<string>();
        foreach (var line in lines)
        {
            if (line.StartsWith("new file mode ", StringComparison.Ordinal) || line.StartsWith("deleted file mode ", StringComparison.Ordinal)
                || line.StartsWith("index ", StringComparison.Ordinal))
            {
                continue;
            }

            if (line == "--- /dev/null" && plus is not null)
            {
                result.Add("--- " + SwapSide(plus["+++ ".Length..], 'b', 'a'));
                continue;
            }

            if (line == "+++ /dev/null" && minus is not null)
            {
                result.Add("+++ " + SwapSide(minus["--- ".Length..], 'a', 'b'));
                continue;
            }

            result.Add(line);
        }

        return string.Join("\n", result) + "\n";
    }

    /// <summary>"b/x" → "a/x", also quoted ("\"b/x\"" → "\"a/x\"").</summary>
    private static string SwapSide(string path, char from, char to)
    {
        if (path.StartsWith($"\"{from}/", StringComparison.Ordinal))
        {
            return $"\"{to}/" + path[3..];
        }

        return path.StartsWith($"{from}/", StringComparison.Ordinal) ? $"{to}/" + path[2..] : path;
    }

    /// <summary>One line of a hunk as the patch writes it (LineIndex: its index in the hunk, -1 for a line the builder added).</summary>
    private sealed class Entry(char prefix, DiffLine line, int lineIndex)
    {
        public char Prefix { get; set; } = prefix;

        public DiffLine Line { get; } = line;

        public int LineIndex { get; } = lineIndex;

        public bool NoNewline { get; set; }

        public int MarkerIndex { get; set; } = -1;
    }
}
