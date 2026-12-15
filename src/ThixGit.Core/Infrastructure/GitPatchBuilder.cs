using System.Text;
using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Builds the patch for partial staging from a <see cref="FileDiff"/> and a selection of hunks or lines (git apply --recount reads it).
/// Forward (stage: index → work tree): an unselected '-' line stays in the file and becomes context, an unselected '+' line is left out.
/// Reverse (unstage with --cached -R, discard with -R): the "new" side must match what is there now, so an unselected '+' line becomes
/// context and an unselected '-' line is left out. A partial patch of a new or deleted file becomes a change of the file (its header is
/// rewritten); hunk starts are recounted so later hunks still fit.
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

        for (var hunkIndex = 0; hunkIndex < diff.Hunks.Count; hunkIndex++)
        {
            var hunk = diff.Hunks[hunkIndex];
            var text = new StringBuilder();
            int oldCount = 0, newCount = 0;
            var hasChange = false;
            var lastEmitted = false;
            for (var lineIndex = 0; lineIndex < hunk.Lines.Count; lineIndex++)
            {
                var line = hunk.Lines[lineIndex];
                var selected = wholeHunks.Contains(hunkIndex) || lines.Contains((hunkIndex, lineIndex));
                switch (line.Kind)
                {
                    case DiffLineKind.Context:
                        Emit(text, ' ', line);
                        oldCount++;
                        newCount++;
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Removed when selected:
                        Emit(text, '-', line);
                        oldCount++;
                        hasChange = true;
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Added when selected:
                        Emit(text, '+', line);
                        newCount++;
                        hasChange = true;
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Removed when !reverse:
                    case DiffLineKind.Added when reverse:
                        Emit(text, ' ', line);
                        oldCount++;
                        newCount++;
                        lastEmitted = true;
                        break;
                    case DiffLineKind.Removed:
                    case DiffLineKind.Added:
                        lastEmitted = false;
                        break;
                    case DiffLineKind.NoNewlineAtEnd when lastEmitted:
                        text.Append("\\ No newline at end of file\n");
                        break;
                }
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

        return Header(diff.RawPatchHeader, oldSideHasLines, newSideHasLines) + body;
    }

    /// <summary>The bytes for git apply's standard input, in the encoding the diff was read with.</summary>
    public static byte[] Encode(FileDiff diff, string patch) =>
        diff.TextEncoding == "latin1" ? Encoding.Latin1.GetBytes(patch) : new UTF8Encoding(false).GetBytes(patch);

    private static void Emit(StringBuilder text, char prefix, DiffLine line) =>
        text.Append(prefix).Append(line.Text).Append(line.HasCarriageReturn ? "\r\n" : "\n");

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
    /// file; a deleted file whose patch keeps lines on the new side is a change too.
    /// </summary>
    private static string Header(string rawHeader, bool oldSideHasLines, bool newSideHasLines)
    {
        var lines = rawHeader.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        var isNew = lines.Any(line => line.StartsWith("new file mode ", StringComparison.Ordinal)) || lines.Contains("--- /dev/null");
        var isDeleted = lines.Any(line => line.StartsWith("deleted file mode ", StringComparison.Ordinal)) || lines.Contains("+++ /dev/null");
        var convert = (isNew && oldSideHasLines) || (isDeleted && newSideHasLines);
        if (!convert)
        {
            return string.Join("\n", lines) + "\n";
        }

        var minus = lines.FirstOrDefault(line => line.StartsWith("--- ", StringComparison.Ordinal));
        var plus = lines.FirstOrDefault(line => line.StartsWith("+++ ", StringComparison.Ordinal));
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
}
