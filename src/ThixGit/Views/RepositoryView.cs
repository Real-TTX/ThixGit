using Avalonia.Controls;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// STUB (wave B seam, docs/UI.md): one open repository – toolbar, refs sidebar, commit graph, details / staging, diff. Owner B2 replaces it.
/// Several instances live at once (one per open repository).
/// </summary>
public sealed class RepositoryView : UserControl
{
    public RepositoryView(string root, RepositoryRecord? record)
    {
        Root = root;
        Title = record?.Name ?? Path.GetFileName(root.TrimEnd('/', '\\'));
        Content = new TextBlock { Text = Title };
    }

    public string Root { get; }

    public string Title { get; private set; }

    public string? CurrentBranch { get; private set; }

    public event EventHandler? TitleChanged;

    public Task RefreshAsync() => Task.CompletedTask;

    public void FocusSearch()
    {
    }

    public void Detach() => TitleChanged = null;
}
