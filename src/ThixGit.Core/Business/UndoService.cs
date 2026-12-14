using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>STUB – see docs/API.md; the engine agent implements it.</summary>
public static class UndoService
{
    public static event EventHandler<string>? Changed;
    public static UndoEntry? NextUndo(string root) => throw new NotImplementedException();
    public static UndoEntry? NextRedo(string root) => throw new NotImplementedException();
    public static string? WhyNotUndo(string root) => throw new NotImplementedException();
    public static Task UndoAsync(string root, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public static Task RedoAsync(string root, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    /// <summary>GitService records an action that worked (the engine agent implements the store; the stub ignores it).</summary>
    public static void Record(string root, UndoAction action) { }
}
