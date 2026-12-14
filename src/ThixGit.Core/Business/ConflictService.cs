using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>STUB – see docs/API.md; the engine agent implements it.</summary>
public static class ConflictService
{
    public static ConflictFile Parse(string text) => throw new NotImplementedException();
    public static string Compose(ConflictFile file, IReadOnlyList<ConflictChoice> choices) => throw new NotImplementedException();
    public static Task<ConflictFile> LoadAsync(string root, string path, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public static Task SaveResolvedAsync(string root, string path, string text, CancellationToken cancellationToken = default) => throw new NotImplementedException();
}
