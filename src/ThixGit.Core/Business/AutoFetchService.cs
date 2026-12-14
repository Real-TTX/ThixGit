using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>STUB – see docs/API.md; the engine agent implements it.</summary>
public static class AutoFetchService
{
    public static event EventHandler<(string Root, string Branch, int NewCommits)>? NewCommitsOnUpstream;
    public static void Watch(string root) => throw new NotImplementedException();
    public static void Unwatch(string root) => throw new NotImplementedException();
    public static void Start() => throw new NotImplementedException();
    public static void Stop() => throw new NotImplementedException();
    public static bool IsPaused { get; set; }
}
