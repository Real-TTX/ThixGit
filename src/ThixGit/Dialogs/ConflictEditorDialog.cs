using Avalonia.Controls;

namespace ThixGit.Dialogs;

/// <summary>STUB (wave B seam, docs/UI.md): resolve the conflicts of one file. Owner B3 replaces it. True = resolved and staged.</summary>
public static class ConflictEditorDialog
{
    public static Task<bool> ShowAsync(Window owner, string root, string path) => Task.FromResult(false);
}
