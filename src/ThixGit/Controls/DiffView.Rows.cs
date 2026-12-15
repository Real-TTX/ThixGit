using ThixGit.Core.Git;

namespace ThixGit.Controls;

/// <summary>What a row of a <see cref="DiffView"/> shows.</summary>
public enum DiffRowKind
{
    /// <summary>A note above the hunks (a changed file mode).</summary>
    Notice,

    /// <summary>The header of a hunk ("@@ -12,7 +12,9 @@") with its buttons.</summary>
    HunkHeader,

    /// <summary>One line (unified) or one pair of lines (side by side).</summary>
    Line,
}

/// <summary>
/// One row of a <see cref="DiffView"/>: <see cref="Left"/> and <see cref="Right"/> are indexes into <c>Hunks[Hunk].Lines</c> (-1 = nothing on
/// that side). Unified rows carry the same index on both sides; side by side the old side (context, removed) is left, the new side (context,
/// added) right – a removed line and the added line that replaced it share a row.
/// </summary>
public readonly record struct DiffRow(DiffRowKind Kind, int Hunk, int Left, int Right)
{
    /// <summary>The distinct line indexes of the row (one for unified and context rows, up to two side by side).</summary>
    public IEnumerable<int> Lines()
    {
        if (Left >= 0)
        {
            yield return Left;
        }

        if (Right >= 0 && Right != Left)
        {
            yield return Right;
        }
    }
}

/// <summary>The rows of a diff in a layout, and the words that changed between a removed line and the added line that replaced it.</summary>
public static class DiffRows
{
    /// <summary>The rows of <paramref name="diff"/> in <paramref name="layout"/> (a notice row first when the file mode changed).</summary>
    public static IReadOnlyList<DiffRow> Build(FileDiff? diff, DiffLayout layout)
    {
        var rows = new List<DiffRow>();
        if (diff is null || diff.IsBinary || diff.IsTooLarge)
        {
            return rows;
        }

        if (HasModeChange(diff) && diff.Hunks.Count > 0)
        {
            rows.Add(new DiffRow(DiffRowKind.Notice, -1, -1, -1));
        }

        for (var hunk = 0; hunk < diff.Hunks.Count; hunk++)
        {
            rows.Add(new DiffRow(DiffRowKind.HunkHeader, hunk, -1, -1));
            var lines = diff.Hunks[hunk].Lines;
            if (layout == DiffLayout.Unified)
            {
                for (var line = 0; line < lines.Count; line++)
                {
                    rows.Add(new DiffRow(DiffRowKind.Line, hunk, line, line));
                }

                continue;
            }

            AddSideBySide(rows, hunk, lines);
        }

        return rows;
    }

    /// <summary>Whether the file mode changed (100644 → 100755).</summary>
    public static bool HasModeChange(FileDiff diff) =>
        diff.OldMode is { Length: > 0 } && diff.NewMode is { Length: > 0 } && diff.OldMode != diff.NewMode;

    private static void AddSideBySide(List<DiffRow> rows, int hunk, IReadOnlyList<DiffLine> lines)
    {
        var index = 0;
        while (index < lines.Count)
        {
            var line = lines[index];
            if (line.Kind == DiffLineKind.Context)
            {
                rows.Add(new DiffRow(DiffRowKind.Line, hunk, index, index));
                index++;
                continue;
            }

            if (line.Kind == DiffLineKind.NoNewlineAtEnd)
            {
                // after a context line (both sides end without a newline)
                rows.Add(new DiffRow(DiffRowKind.Line, hunk, index, index));
                index++;
                continue;
            }

            // a block of removed and added lines: pair them in order, the "\ No newline" notes of each side in one last row
            var removed = new List<int>();
            var added = new List<int>();
            int leftMarker = -1, rightMarker = -1;
            var previous = DiffLineKind.Context;
            while (index < lines.Count && lines[index].Kind != DiffLineKind.Context)
            {
                var kind = lines[index].Kind;
                if (kind == DiffLineKind.Removed)
                {
                    removed.Add(index);
                }
                else if (kind == DiffLineKind.Added)
                {
                    added.Add(index);
                }
                else if (previous == DiffLineKind.Removed)
                {
                    leftMarker = index;
                }
                else
                {
                    rightMarker = index;
                }

                if (kind != DiffLineKind.NoNewlineAtEnd)
                {
                    previous = kind;
                }

                index++;
            }

            for (var pair = 0; pair < Math.Max(removed.Count, added.Count); pair++)
            {
                rows.Add(new DiffRow(DiffRowKind.Line, hunk, pair < removed.Count ? removed[pair] : -1, pair < added.Count ? added[pair] : -1));
            }

            if (leftMarker >= 0 || rightMarker >= 0)
            {
                rows.Add(new DiffRow(DiffRowKind.Line, hunk, leftMarker, rightMarker));
            }
        }
    }

    /// <summary>
    /// The changed words of every removed line that an added line replaced (the n-th removed line of a block with its n-th added line), keyed by
    /// (hunk, line): ranges of characters into <see cref="DiffLine.Text"/>. Lines that have (nearly) nothing in common get no marks.
    /// </summary>
    public static Dictionary<(int Hunk, int Line), IReadOnlyList<(int Start, int Length)>> WordChanges(FileDiff? diff)
    {
        var result = new Dictionary<(int, int), IReadOnlyList<(int, int)>>();
        if (diff is null)
        {
            return result;
        }

        for (var hunk = 0; hunk < diff.Hunks.Count; hunk++)
        {
            var lines = diff.Hunks[hunk].Lines;
            var index = 0;
            while (index < lines.Count)
            {
                if (lines[index].Kind is DiffLineKind.Context or DiffLineKind.NoNewlineAtEnd)
                {
                    index++;
                    continue;
                }

                var removed = new List<int>();
                var added = new List<int>();
                while (index < lines.Count && lines[index].Kind is not DiffLineKind.Context)
                {
                    if (lines[index].Kind == DiffLineKind.Removed)
                    {
                        removed.Add(index);
                    }
                    else if (lines[index].Kind == DiffLineKind.Added)
                    {
                        added.Add(index);
                    }

                    index++;
                }

                for (var pair = 0; pair < Math.Min(removed.Count, added.Count); pair++)
                {
                    var (oldRanges, newRanges) = Compare(lines[removed[pair]].Text, lines[added[pair]].Text);
                    if (oldRanges.Count > 0 || newRanges.Count > 0)
                    {
                        result[(hunk, removed[pair])] = oldRanges;
                        result[(hunk, added[pair])] = newRanges;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// The changed character ranges of two versions of a line: a word diff (longest common subsequence of words, spaces and signs) for lines of
    /// normal length, the common prefix and suffix for very long ones. Empty when the lines share less than a third of their text.
    /// </summary>
    public static (List<(int Start, int Length)> Old, List<(int Start, int Length)> New) Compare(string oldText, string newText)
    {
        if (oldText == newText)
        {
            return ([], []);
        }

        var oldTokens = Tokenize(oldText);
        var newTokens = Tokenize(newText);
        bool[] oldKept, newKept;
        if ((long)oldTokens.Count * newTokens.Count <= 60_000)
        {
            (oldKept, newKept) = CommonTokens(oldText, oldTokens, newText, newTokens);
        }
        else
        {
            (oldKept, newKept) = PrefixSuffix(oldText, oldTokens, newText, newTokens);
        }

        var common = 0;
        for (var token = 0; token < oldTokens.Count; token++)
        {
            if (oldKept[token])
            {
                common += oldTokens[token].Length;
            }
        }

        var longer = Math.Max(oldText.Trim().Length, newText.Trim().Length);
        if (longer == 0 || common < longer / 3.0)
        {
            return ([], []);
        }

        return (Ranges(oldTokens, oldKept), Ranges(newTokens, newKept));
    }

    /// <summary>Words (letters, digits, '_'), runs of white space, and every other character on its own.</summary>
    private static List<(int Start, int Length)> Tokenize(string text)
    {
        var tokens = new List<(int, int)>();
        var index = 0;
        while (index < text.Length)
        {
            var start = index;
            var c = text[index];
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_'))
                {
                    index++;
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                while (index < text.Length && char.IsWhiteSpace(text[index]))
                {
                    index++;
                }
            }
            else
            {
                index++;
            }

            tokens.Add((start, index - start));
        }

        return tokens;
    }

    private static (bool[] Old, bool[] New) CommonTokens(string oldText, List<(int Start, int Length)> oldTokens, string newText, List<(int Start, int Length)> newTokens)
    {
        var n = oldTokens.Count;
        var m = newTokens.Count;
        var table = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                table[i, j] = Same(oldText, oldTokens[i], newText, newTokens[j])
                    ? table[i + 1, j + 1] + 1
                    : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }

        var oldKept = new bool[n];
        var newKept = new bool[m];
        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (Same(oldText, oldTokens[a], newText, newTokens[b]))
            {
                oldKept[a++] = true;
                newKept[b++] = true;
            }
            else if (table[a + 1, b] >= table[a, b + 1])
            {
                a++;
            }
            else
            {
                b++;
            }
        }

        return (oldKept, newKept);
    }

    private static (bool[] Old, bool[] New) PrefixSuffix(string oldText, List<(int Start, int Length)> oldTokens, string newText, List<(int Start, int Length)> newTokens)
    {
        var oldKept = new bool[oldTokens.Count];
        var newKept = new bool[newTokens.Count];
        var prefix = 0;
        while (prefix < oldTokens.Count && prefix < newTokens.Count && Same(oldText, oldTokens[prefix], newText, newTokens[prefix]))
        {
            oldKept[prefix] = newKept[prefix] = true;
            prefix++;
        }

        var suffix = 0;
        while (suffix < oldTokens.Count - prefix && suffix < newTokens.Count - prefix
               && Same(oldText, oldTokens[^(suffix + 1)], newText, newTokens[^(suffix + 1)]))
        {
            oldKept[oldTokens.Count - 1 - suffix] = newKept[newTokens.Count - 1 - suffix] = true;
            suffix++;
        }

        return (oldKept, newKept);
    }

    private static bool Same(string a, (int Start, int Length) x, string b, (int Start, int Length) y) =>
        x.Length == y.Length && string.CompareOrdinal(a, x.Start, b, y.Start, x.Length) == 0;

    /// <summary>The changed tokens as character ranges; neighbours (also across a single space between two changes) become one range.</summary>
    private static List<(int Start, int Length)> Ranges(List<(int Start, int Length)> tokens, bool[] kept)
    {
        var ranges = new List<(int Start, int Length)>();
        for (var token = 0; token < tokens.Count; token++)
        {
            if (kept[token])
            {
                continue;
            }

            var (start, length) = tokens[token];
            if (ranges.Count > 0)
            {
                var last = ranges[^1];
                var gapIsOneKeptSpace = token >= 2 && !kept[token - 2] && kept[token - 1] && tokens[token - 1].Length == 1 && last.Start + last.Length == tokens[token - 1].Start;
                if (last.Start + last.Length == start || gapIsOneKeptSpace)
                {
                    ranges[^1] = (last.Start, start + length - last.Start);
                    continue;
                }
            }

            ranges.Add((start, length));
        }

        return ranges;
    }
}
