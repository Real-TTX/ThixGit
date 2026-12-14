using Avalonia;
using ThixGit.Core.Git;

namespace ThixGit.Controls.Graph;

/// <summary>What a chip in the refs column shows.</summary>
internal enum GraphChipKind
{
    LocalBranch,
    RemoteBranch,
    Tag,
    Stash,
    Head,

    /// <summary>"+n": the labels that did not fit.</summary>
    More,
}

/// <summary>
/// One chip of the refs column: a label (a local branch carries its upstream when both point at the same commit – one pill with both icons)
/// or "+n" for the labels that did not fit (<see cref="Hidden"/>).
/// </summary>
internal sealed record GraphChip(GraphChipKind Kind, string Text, GraphRefLabel? Label, GraphRefLabel? Upstream = null)
{
    public bool IsCurrent => Label?.IsCurrent == true;

    /// <summary>For "+n": every label of the row (the tooltip lists them all).</summary>
    public IReadOnlyList<GraphRefLabel> Hidden { get; init; } = [];

    /// <summary>A branch can be dragged onto another row.</summary>
    public bool IsDraggable => Kind is GraphChipKind.LocalBranch or GraphChipKind.RemoteBranch;

    /// <summary>The tooltip: the full name, with the upstream of a merged pill, or the list of "+n".</summary>
    public string ToolTip => Kind switch
    {
        GraphChipKind.More => string.Join(Environment.NewLine, Hidden.Select(label => label.Name)),
        _ when Upstream is not null => $"{Text}  ↔  {Upstream.Name}",
        _ => Text,
    };
}

/// <summary>A chip and where it was laid out.</summary>
internal readonly record struct PlacedChip(GraphChip Chip, Rect Bounds, double TextWidth);

/// <summary>Groups the labels of a row into chips: the current branch first, then local branches (with their upstream merged in), remote
/// branches, tags, stashes; HEAD (detached) last.</summary>
internal static class GraphChips
{
    public static List<GraphChip> Group(IReadOnlyList<GraphRefLabel> labels)
    {
        var chips = new List<GraphChip>(labels.Count);
        var locals = labels.Where(label => label.Kind == RefKind.LocalBranch).OrderByDescending(label => label.IsCurrent).ToList();
        var merged = new HashSet<GraphRefLabel>();
        var upstreams = new Dictionary<GraphRefLabel, GraphRefLabel>();
        foreach (var remote in labels.Where(label => label.Kind == RefKind.RemoteBranch && label.IsUpstreamOf))
        {
            var local = locals.FirstOrDefault(candidate => !upstreams.ContainsKey(candidate) && remote.Name.EndsWith("/" + candidate.Name, StringComparison.Ordinal))
                        ?? locals.FirstOrDefault(candidate => !upstreams.ContainsKey(candidate));
            if (local is null)
            {
                continue;
            }

            upstreams[local] = remote;
            merged.Add(remote);
        }

        foreach (var local in locals)
        {
            chips.Add(new GraphChip(GraphChipKind.LocalBranch, local.Name, local, upstreams.GetValueOrDefault(local)));
        }

        foreach (var label in labels.Where(label => label.Kind == RefKind.RemoteBranch && !merged.Contains(label)))
        {
            chips.Add(new GraphChip(GraphChipKind.RemoteBranch, label.Name, label));
        }

        foreach (var (kind, chipKind) in new[] { (RefKind.Tag, GraphChipKind.Tag), (RefKind.Stash, GraphChipKind.Stash), (RefKind.Head, GraphChipKind.Head) })
        {
            chips.AddRange(labels.Where(label => label.Kind == kind).Select(label => new GraphChip(chipKind, label.Name, label)));
        }

        return chips;
    }
}
