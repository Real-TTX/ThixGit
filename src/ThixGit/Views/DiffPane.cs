using Avalonia.Controls;
using ThixGit.Controls;
using ThixGit.Core.Git;

namespace ThixGit.Views;

/// <summary>STUB (wave B seam, docs/UI.md): header + DiffView (or blame / file history) for one repository. Owner B3 replaces it.</summary>
public sealed class DiffPane : UserControl
{
    public DiffPane(string root) => Root = root;

    public string Root { get; }

    public event EventHandler? Closed;

    public event EventHandler<string>? CommitActivated;

    public Task ShowAsync(DiffRequest request, DiffActions actions) => Task.CompletedTask;

    public Task ShowBlameAsync(string path, string? sha) => Task.CompletedTask;

    public Task ShowHistoryAsync(string path) => Task.CompletedTask;

    internal void RaiseForStub()
    {
        Closed?.Invoke(this, EventArgs.Empty);
        CommitActivated?.Invoke(this, "");
    }
}
