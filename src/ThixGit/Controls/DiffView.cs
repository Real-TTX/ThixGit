using Avalonia.Controls;
using ThixGit.Core.Git;

namespace ThixGit.Controls;

public enum DiffLayout { Unified, SideBySide }

[Flags]
public enum DiffActions { None = 0, Stage = 1, Unstage = 2, Discard = 4 }

/// <summary>STUB (wave B seam, docs/UI.md): a drawn, virtualized diff of one file. Owner B3 replaces it.</summary>
public sealed class DiffView : Control
{
    public FileDiff? Diff { get; set; }

    public DiffLayout Layout { get; set; }

    public DiffActions Actions { get; set; }

    public int TabWidth { get; set; } = 4;

    public event EventHandler<PatchSelection>? StageRequested;

    public event EventHandler<PatchSelection>? UnstageRequested;

    public event EventHandler<PatchSelection>? DiscardRequested;

    internal void RaiseForStub(PatchSelection selection)
    {
        StageRequested?.Invoke(this, selection);
        UnstageRequested?.Invoke(this, selection);
        DiscardRequested?.Invoke(this, selection);
    }
}
