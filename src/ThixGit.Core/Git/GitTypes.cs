// The types of the git engine (shared by the business layer and the UI). See docs/API.md.
namespace ThixGit.Core.Git;

public sealed record GitSignature(string Name, string Email, DateTimeOffset When);

public sealed record CommitInfo
{
    public required string Sha { get; init; }
    public string ShortSha => Sha.Length > 7 ? Sha[..7] : Sha;
    public IReadOnlyList<string> Parents { get; init; } = [];
    public required GitSignature Author { get; init; }
    public required GitSignature Committer { get; init; }
    public string Subject { get; init; } = "";
    public string Body { get; init; } = "";
    public bool IsMerge => Parents.Count > 1;
}

public enum RefKind { LocalBranch, RemoteBranch, Tag, Stash, Head }

public sealed record GitRef
{
    public required string FullName { get; init; }        // refs/heads/main, refs/remotes/origin/main, refs/tags/v1
    public required string Name { get; init; }            // main, origin/main, v1
    public required RefKind Kind { get; init; }
    public required string TargetSha { get; init; }       // the commit (tags peeled)
    public string? Remote { get; init; }                  // origin (remote branches)
    public string? Upstream { get; init; }                // origin/main (local branches)
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public bool IsUpstreamGone { get; init; }
    public bool IsCurrent { get; init; }                  // HEAD points here
    public string? TagMessage { get; init; }              // annotated tags
}

public sealed record StashInfo(int Index, string Sha, string Message, DateTimeOffset When, string BaseSha);
public sealed record RemoteInfo(string Name, string FetchUrl, string PushUrl);
public enum SubmoduleState { Current, Modified, NotInitialized, Conflict }
public sealed record SubmoduleInfo(string Path, string Url, string Sha, SubmoduleState State);
public sealed record WorktreeInfo(string Path, string? Branch, string HeadSha, bool IsMain, bool IsLocked, bool IsCurrent);

public enum FileChangeKind { Added, Modified, Deleted, Renamed, Copied, TypeChanged, Untracked, Conflicted }
public sealed record FileChange
{
    public required string Path { get; init; }           // repo-relative, forward slashes
    public string? OldPath { get; init; }                // renames/copies
    public required FileChangeKind Kind { get; init; }
    public int Additions { get; init; }                  // -1 = binary/unknown
    public int Deletions { get; init; }
    public ConflictKind Conflict { get; init; }          // only when Kind == Conflicted
}
public enum ConflictKind { None, BothModified, BothAdded, DeletedByUs, DeletedByThem, AddedByUs, AddedByThem, BothDeleted }

public enum RepositoryOperation { None, Merge, Rebase, RebaseInteractive, CherryPick, Revert, Bisect, ApplyMailbox }

public sealed record WorkingTreeStatus
{
    public string? Branch { get; init; }                 // null = detached
    public string? HeadSha { get; init; }                // null = no commit yet
    public string? Upstream { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public IReadOnlyList<FileChange> Staged { get; init; } = [];
    public IReadOnlyList<FileChange> Unstaged { get; init; } = [];   // incl. untracked
    public IReadOnlyList<FileChange> Conflicted { get; init; } = [];
    public RepositoryOperation Operation { get; init; }
    public string? OperationDetail { get; init; }       // "3/7" while rebasing, the merged branch …
    public bool IsClean => Staged.Count == 0 && Unstaged.Count == 0 && Conflicted.Count == 0;
}

public sealed record RepositoryInfo(string Root, string GitDir, bool IsBare, string? HeadBranch, bool IsEmpty);

public enum DiffLineKind { Context, Added, Removed, NoNewlineAtEnd }
public sealed record DiffLine(DiffLineKind Kind, string Text, int? OldNumber, int? NewNumber)
{
    /// <summary>The line ended with "\r\n" in the file (Text never holds the '\r'; partial patches put it back).</summary>
    public bool HasCarriageReturn { get; init; }
}
public sealed record DiffHunk(int OldStart, int OldCount, int NewStart, int NewCount, string Header, IReadOnlyList<DiffLine> Lines);
public sealed record FileDiff
{
    public required string Path { get; init; }
    public string? OldPath { get; init; }
    public required FileChangeKind Kind { get; init; }
    public bool IsBinary { get; init; }
    public bool IsTooLarge { get; init; }               // > 5 MB or > 20 000 lines: not parsed
    public string? OldMode { get; init; }
    public string? NewMode { get; init; }
    public IReadOnlyList<DiffHunk> Hunks { get; init; } = [];
    public string RawPatchHeader { get; init; } = "";   // "diff --git …" up to the first @@ (for building partial patches)

    /// <summary>How git's output was decoded: "utf-8", or "latin1" when it was no valid UTF-8 (every byte kept, so partial patches still apply).</summary>
    public string TextEncoding { get; init; } = "utf-8";
}

public enum DiffSource { WorkingTree /* index → worktree */, Index /* HEAD → index */, Commit /* first parent → commit */, Range /* from → to */ }
public sealed record DiffRequest(DiffSource Source, string Path, string? OldPath = null, string? Sha = null, string? FromSha = null,
    int ContextLines = 3, bool IgnoreWhitespace = false);

/// <summary>A selection inside a FileDiff for partial staging: whole hunks or single lines (indexes into Hunks[h].Lines).</summary>
public sealed record PatchSelection(IReadOnlyList<int> Hunks, IReadOnlyList<(int Hunk, int Line)> Lines);

public sealed record BlameLine(int Number, string Sha, string Author, DateTimeOffset When, string Summary, string Text);

public sealed record LogQuery
{
    public int Skip { get; init; }
    public int Count { get; init; } = 2000;
    public bool AllRefs { get; init; } = true;          // --branches --remotes --tags + stashes' commits not included
    public string? Ref { get; init; }                   // instead of all refs
    public string? Path { get; init; }                  // file history (--follow when a single file)
    public string? Search { get; init; }                // message (--grep -i), author (--author) or a sha prefix
}

public sealed record CommitDetails(CommitInfo Commit, IReadOnlyList<FileChange> Files);

public enum ResetMode { Soft, Mixed, Hard, Keep }
public enum PullMode { Merge, Rebase, FastForwardOnly }
public enum FastForwardMode { Auto, Only, Never }
public enum ConflictSide { Ours, Theirs }

public sealed record CommitRequest(string Message, bool Amend = false, bool AllowEmpty = false, bool SignOff = false);
public sealed record PushRequest(string Remote, string Branch, string? RemoteBranch = null, bool SetUpstream = false,
    bool ForceWithLease = false, bool Tags = false);
public sealed record MergeRequest(string Source, FastForwardMode FastForward = FastForwardMode.Auto, bool Squash = false, string? Message = null);

public enum RebaseAction { Pick, Reword, Edit, Squash, Fixup, Drop }
public sealed record RebaseStep(RebaseAction Action, string Sha, string Subject, string? NewMessage = null);

public sealed record GitOperationResult(bool Success, bool HasConflicts, string Output, string? NewHeadSha = null);

public sealed record GitProgress(string Phase, int? Percent, string Line)   // Phase: "Receiving objects", "Resolving deltas", …
{
    /// <summary>False once the action changes the working tree and must not be cancelled any more (Pull's merge/rebase): hide "Abbrechen".</summary>
    public bool CanCancel { get; init; } = true;
}

/// <summary>git itself failed (exit code ≠ 0, not a conflict). Message is German for the person; Details is git's stderr.</summary>
public sealed class GitException(string message, string details, int exitCode) : Exception(message)
{
    public string Details { get; } = details;
    public int ExitCode { get; } = exitCode;
    public bool IsAuthenticationFailure { get; init; }
    public bool IsNetworkFailure { get; init; }
    public bool IsRejected { get; init; }                // push rejected (non-fast-forward)

    /// <summary>What went wrong, as far as git's message tells (Unknown otherwise).</summary>
    public GitFailure Failure { get; init; }
}

/// <summary>The kinds of failure GitCli recognises in git's error output (LC_ALL=C, so English).</summary>
public enum GitFailure
{
    Unknown,
    GitMissing,
    NotARepository,
    UnsafeRepository,
    Authentication,
    Network,
    Rejected,
    LocalChangesWouldBeOverwritten,
    UncommittedChanges,
    NothingToCommit,
    NotFullyMerged,
    AlreadyExists,
    NotFound,
    Conflict,
    Locked,
    MissingIdentity,
    SigningFailed,
    NoCommits,
    Timeout,
}

public sealed record GitInstallation(string Path, Version Version, string Source /* settings, PATH, bundled, … */);

/// <summary>A question of git or ssh for a credential (askpass).</summary>
public sealed record CredentialPrompt(string Prompt, string? Host, bool IsSecret, bool IsPassphrase);

/// <summary>A conflicted file split into common parts and conflict regions.</summary>
public sealed record ConflictFile(IReadOnlyList<ConflictBlock> Blocks, string LineEnding)
{
    /// <summary>The last line ended with <see cref="LineEnding"/> (false: "no newline at end of file" – Compose keeps it so).</summary>
    public bool EndsWithLineEnding { get; init; } = true;

    /// <summary>How long the markers are (7, or the file's conflict-marker-size attribute); Compose writes unresolved regions with it.</summary>
    public int MarkerSize { get; init; } = 7;

    /// <summary>The conflict regions in order (one choice each for Compose).</summary>
    public IReadOnlyList<ConflictRegion> Regions => Blocks.OfType<ConflictRegion>().ToList();
}

public abstract record ConflictBlock;
public sealed record CommonBlock(IReadOnlyList<string> Lines) : ConflictBlock;
public sealed record ConflictRegion(IReadOnlyList<string> Ours, IReadOnlyList<string>? Base, IReadOnlyList<string> Theirs,
    string OursLabel, string TheirsLabel) : ConflictBlock
{
    /// <summary>The label after "|||||||" (diff3 style); empty without a base.</summary>
    public string BaseLabel { get; init; } = "";
}
public enum ConflictChoice { Unresolved, Ours, Theirs, OursThenTheirs, TheirsThenOurs, Base }

public enum RepositoryChangeKind { Status, Refs, Head, Stashes, Remotes, Config, All }

/// <summary>What UndoService needs to take an action back (recorded by GitService after a write that worked).</summary>
public enum UndoKind { Commit, Amend, Checkout, CreateBranch, DeleteBranch, RenameBranch, CreateTag, DeleteTag, Reset, Merge, Rebase, CherryPick, Revert, Stash }
public sealed record UndoAction(UndoKind Kind, string Description, string? HeadBefore, string? HeadAfter,
    string? BranchBefore = null, string? RefName = null, string? RefSha = null, string? OtherName = null, string? TagMessage = null);
public sealed record UndoEntry(string Description, DateTimeOffset When)
{
    /// <summary>What kind of action it was (the icon of the toolbar's tooltip).</summary>
    public UndoKind Kind { get; init; }
}
