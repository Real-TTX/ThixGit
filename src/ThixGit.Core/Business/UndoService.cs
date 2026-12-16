using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// Undo and redo of the toolbar (docs/API.md §2). GitService records every write that worked (<see cref="Record"/>); per repository the
/// last <see cref="Capacity"/> actions stay in memory (an undo stack and a redo stack; a new action clears the redo stack). Undo takes an
/// action back with git itself – never through GitService, so undo and redo record nothing new:
/// Commit/Amend → reset --soft to the commit before (the changes stay staged), Checkout → back to the branch (or commit) before, a branch
/// or tag created → deleted, deleted → created again, renamed → back, Reset → the same mode back (hard/keep with --keep),
/// Merge/Rebase/Cherry-Pick/Revert → reset --keep to the commit before, Stash → stash pop. Redo does the action again.
/// Before anything moves it is checked that nothing changed since (HEAD, the branch, the refs, no operation in progress) and that no local
/// change would be lost; <see cref="WhyNotUndo"/> says why not in German. The protected branches of <see cref="AccessPolicy"/> apply like
/// for GitService.
/// </summary>
public static class UndoService
{
    /// <summary>How many actions per repository are remembered.</summary>
    public const int Capacity = 20;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, History> Histories = new(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal);

    private static readonly AsyncLocal<bool> Suppressed = new();
    private static readonly SemaphoreSlim Running = new(1, 1);
    private static readonly GitRunOptions ReadOptions = new() { IsRead = true, Check = false };

    /// <summary>The undo or redo stack of a repository changed (the root).</summary>
    public static event EventHandler<string>? Changed;

    public static UndoEntry? NextUndo(string root) => ToEntry(Peek(root, redo: false));

    public static UndoEntry? NextRedo(string root) => ToEntry(Peek(root, redo: true));

    /// <summary>Why the next undo cannot run (German); null when it can. Runs git (a few reads) – prefer <see cref="WhyNotUndoAsync"/>.</summary>
    public static string? WhyNotUndo(string root) => Task.Run(() => WhyNotUndoAsync(root)).GetAwaiter().GetResult();

    /// <summary>Why the next redo cannot run (German); null when it can.</summary>
    public static string? WhyNotRedo(string root) => Task.Run(() => WhyNotRedoAsync(root)).GetAwaiter().GetResult();

    public static Task<string?> WhyNotUndoAsync(string root, CancellationToken cancellationToken = default) => WhyNotAsync(root, redo: false, cancellationToken);

    public static Task<string?> WhyNotRedoAsync(string root, CancellationToken cancellationToken = default) => WhyNotAsync(root, redo: true, cancellationToken);

    public static Task UndoAsync(string root, CancellationToken cancellationToken = default) => RunAsync(root, redo: false, cancellationToken);

    public static Task RedoAsync(string root, CancellationToken cancellationToken = default) => RunAsync(root, redo: true, cancellationToken);

    /// <summary>GitService records an action that worked. A new action clears the redo stack; nothing is recorded while undo/redo run.</summary>
    public static void Record(string root, UndoAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Suppressed.Value || string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        var key = Key(root);
        lock (Gate)
        {
            if (!Histories.TryGetValue(key, out var history))
            {
                history = new History();
                Histories[key] = history;
            }

            history.Undo.Add(new Item(action, AppClock.UtcNow));
            if (history.Undo.Count > Capacity)
            {
                history.Undo.RemoveAt(0);
            }

            history.Redo.Clear();
            history.Version++;
        }

        Changed?.Invoke(null, key);
    }

    /// <summary>Forgets the history of a repository (its tab closed, it was removed).</summary>
    public static void Clear(string root)
    {
        var key = Key(root);
        lock (Gate)
        {
            if (!Histories.Remove(key))
            {
                return;
            }
        }

        Changed?.Invoke(null, key);
    }

    /// <summary>While the returned scope lives (this async flow), <see cref="Record"/> ignores what GitService records.</summary>
    internal static IDisposable Suppress()
    {
        var before = Suppressed.Value;
        Suppressed.Value = true;
        return new Scope(() => Suppressed.Value = before);
    }

    // ---- running ---------------------------------------------------------------------------------------------------

    private static async Task<string?> WhyNotAsync(string root, bool redo, CancellationToken cancellationToken)
    {
        var item = Peek(root, redo);
        if (item is null)
        {
            return redo ? T("Es gibt nichts wiederherzustellen.", "There is nothing to redo.") : T("Es gibt nichts rückgängig zu machen.", "There is nothing to undo.");
        }

        try
        {
            return (await PlanAsync(root, item, redo, cancellationToken)).Reason;
        }
        catch (BusinessException exception)
        {
            return exception.Message;
        }
        catch (GitException exception)
        {
            return exception.Message;
        }
    }

    private static async Task RunAsync(string root, bool redo, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            throw new BusinessException(T("Den Ordner des Repositories gibt es nicht.", "The repository's folder does not exist."), "root");
        }

        await Running.WaitAsync(cancellationToken);
        try
        {
            var item = Peek(root, redo, out var version) ?? throw new BusinessException(redo ? T("Es gibt nichts wiederherzustellen.", "There is nothing to redo.") : T("Es gibt nichts rückgängig zu machen.", "There is nothing to undo."));
            var plan = await PlanAsync(root, item, redo, cancellationToken);
            if (plan.Reason is not null || plan.Run is null)
            {
                throw new BusinessException(plan.Reason ?? T("Das lässt sich nicht rückgängig machen.", "This cannot be undone."));
            }

            Item done;
            using (Suppress())
            {
                try
                {
                    done = await plan.Run(cancellationToken);
                }
                catch (GitException exception) when (exception.Failure is GitFailure.LocalChangesWouldBeOverwritten or GitFailure.UncommittedChanges
                                                         or GitFailure.Conflict or GitFailure.AlreadyExists)
                {
                    throw new BusinessException(exception.Message);
                }
                finally
                {
                    GitService.NotifyChanged(root, plan.Kind);
                }
            }

            Log.Info($"{(redo ? "Redo" : "Undo")} {item.Action.Kind} in {root}");
            Move(root, item, done, redo, version);
        }
        finally
        {
            Running.Release();
        }
    }

    /// <summary>
    /// The action that ran leaves its stack and goes onto the other – unless a new action was recorded while it ran (a write of another flow):
    /// that one cleared redo and is newer, so the action that ran is dropped instead of landing on top of it.
    /// </summary>
    private static void Move(string root, Item item, Item done, bool redo, long version)
    {
        var key = Key(root);
        lock (Gate)
        {
            if (!Histories.TryGetValue(key, out var history))
            {
                return;
            }

            var from = redo ? history.Redo : history.Undo;
            var to = redo ? history.Undo : history.Redo;
            from.Remove(item);
            if (history.Version != version)
            {
                Log.Info($"{(redo ? "Redo" : "Undo")} of {item.Action.Kind} in {root}: a new action came meanwhile, the entry is dropped");
            }
            else
            {
                to.Add(done);
            }
            if (to.Count > Capacity)
            {
                to.RemoveAt(0);
            }
        }

        Changed?.Invoke(null, key);
    }

    private static Item? Peek(string root, bool redo) => Peek(root, redo, out _);

    /// <summary>The top of the undo or redo stack and the version of the history (it changes with every <see cref="Record"/>).</summary>
    private static Item? Peek(string root, bool redo, out long version)
    {
        version = 0;
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        lock (Gate)
        {
            if (!Histories.TryGetValue(Key(root), out var history))
            {
                return null;
            }

            version = history.Version;
            var stack = redo ? history.Redo : history.Undo;
            return stack.Count == 0 ? null : stack[^1];
        }
    }

    private static UndoEntry? ToEntry(Item? item) =>
        item is null ? null : new UndoEntry(item.Action.Description, item.When) { Kind = item.Action.Kind };

    private static string Key(string root) => GitParsers.NormalizePath(root);

    // ---- plans -----------------------------------------------------------------------------------------------------

    private static async Task<Plan> PlanAsync(string root, Item item, bool redo, CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(root, cancellationToken);
        if (state.Operation != RepositoryOperation.None)
        {
            return Plan.Refuse(T("Es läuft gerade ein Vorgang (Merge, Rebase …). Schließe ihn zuerst ab oder brich ihn ab.", "An operation is in progress (merge, rebase …). Finish it or abort it first."));
        }

        var action = item.Action;
        return action.Kind switch
        {
            UndoKind.Commit or UndoKind.Amend => redo ? await RedoCommitAsync(root, item, state, cancellationToken) : await UndoCommitAsync(root, item, state, cancellationToken),
            UndoKind.Checkout => redo ? await RedoCheckoutAsync(root, item, state, cancellationToken) : await UndoCheckoutAsync(root, item, state, cancellationToken),
            UndoKind.CreateBranch => redo ? await CreateBranchAgainAsync(root, item, state, cancellationToken) : await UndoCreateBranchAsync(root, item, state, cancellationToken),
            UndoKind.DeleteBranch => redo ? await DeleteBranchAgainAsync(root, item, state, cancellationToken) : await RestoreBranchAsync(root, item, cancellationToken),
            UndoKind.RenameBranch => redo
                ? await RenameAsync(root, item, action.OtherName, action.RefName, cancellationToken)
                : await RenameAsync(root, item, action.RefName, action.OtherName, cancellationToken),
            UndoKind.CreateTag => redo ? await RestoreCreatedTagAsync(root, item, cancellationToken) : await DeleteCreatedTagAsync(root, item, cancellationToken),
            UndoKind.DeleteTag => redo ? await DeleteTagAgainAsync(root, item, cancellationToken) : await RestoreDeletedTagAsync(root, item, cancellationToken),
            UndoKind.Reset => await MoveHeadAsync(root, item, state, redo, ResetModeOf(action.OtherName), cancellationToken),
            UndoKind.Merge or UndoKind.Rebase or UndoKind.CherryPick or UndoKind.Revert => await MoveHeadAsync(root, item, state, redo, "keep", cancellationToken),
            UndoKind.Stash => redo ? await StashAgainAsync(root, item, state, cancellationToken) : await PopStashAsync(root, item, state, cancellationToken),
            _ => Plan.Refuse(T("Das lässt sich nicht rückgängig machen.", "This cannot be undone.")),
        };
    }

    private static async Task<Plan> UndoCommitAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        if (SameHead(state, action.HeadAfter, action.BranchBefore) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        if (action.HeadBefore is null)
        {
            if (action.Kind == UndoKind.Amend || action.BranchBefore is null || action.HeadAfter is null)
            {
                return Plan.Refuse(T("Das lässt sich nicht rückgängig machen.", "This cannot be undone."));
            }

            // the first commit: the branch goes back to "no commit yet", the files stay staged
            return Plan.Of(async token =>
            {
                await GitAsync(root, ["update-ref", "-d", "refs/heads/" + action.BranchBefore, action.HeadAfter], token);
                return item;
            });
        }

        await EnsureMoveAllowedAsync(root, state.Branch, action.HeadBefore, cancellationToken);
        return Plan.Of(async token =>
        {
            await GitAsync(root, ["reset", "-q", "--soft", action.HeadBefore], token);
            return item;
        });
    }

    private static async Task<Plan> RedoCommitAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        if (action.HeadAfter is null)
        {
            return Plan.Refuse(T("Das lässt sich nicht wiederherstellen.", "This cannot be redone."));
        }

        if (SameHead(state, action.HeadBefore, action.BranchBefore) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        if (!await ObjectExistsAsync(root, action.HeadAfter, cancellationToken))
        {
            return Plan.Refuse(T("Den Commit von damals gibt es nicht mehr.", "The commit of back then no longer exists."));
        }

        // no check of the index: a soft reset loses nothing – what is staged now simply shows against the commit again
        if (action.HeadBefore is null)
        {
            return Plan.Of(async token =>
            {
                await GitAsync(root, ["update-ref", "refs/heads/" + action.BranchBefore, action.HeadAfter, ""], token);
                return item;
            });
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, ["reset", "-q", "--soft", action.HeadAfter], token);
            return item;
        });
    }

    private static async Task<Plan> UndoCheckoutAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        if (SameHead(state, action.HeadAfter, action.RefName) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        if (action.HeadBefore is null)
        {
            return Plan.Refuse(T("Vorher war ein Branch ohne Commit ausgecheckt: Dorthin geht es nicht zurück.", "Before, a branch without a commit was checked out: there is no way back to it."));
        }

        string target;
        if (action.BranchBefore is not null)
        {
            if (await BranchShaAsync(root, action.BranchBefore, cancellationToken) is not { } branchSha)
            {
                return Plan.Refuse(F("Den Branch „{0}“ gibt es nicht mehr.", "The branch “{0}” no longer exists.", action.BranchBefore));
            }

            target = branchSha;
        }
        else
        {
            target = action.HeadBefore;
        }

        if (await LostChangesAsync(root, target, cancellationToken) is { } lost)
        {
            return Plan.Refuse(lost);
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, action.BranchBefore is not null ? ["switch", action.BranchBefore] : ["switch", "--detach", action.HeadBefore], token);
            if (action.OtherName is null || action.OtherName == action.BranchBefore || await BranchShaAsync(root, action.OtherName, token) != action.HeadAfter)
            {
                return item;
            }

            // the checkout of a remote branch created this tracking branch: it goes again (redo creates it with its upstream)
            var upstream = await ReadAsync(root, ["rev-parse", "--abbrev-ref", action.OtherName + "@{upstream}"], token);
            await GitAsync(root, ["branch", "-D", action.OtherName], token);
            return item with { Upstream = upstream.Succeeded ? upstream.Output.Trim() : null };
        });
    }

    private static async Task<Plan> RedoCheckoutAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        if (SameHead(state, action.HeadBefore, action.BranchBefore) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        if (action.HeadAfter is null)
        {
            return Plan.Refuse(T("Das lässt sich nicht wiederherstellen.", "This cannot be redone."));
        }

        var branchSha = action.RefName is null ? null : await BranchShaAsync(root, action.RefName, cancellationToken);
        var target = branchSha ?? action.HeadAfter;
        if (await LostChangesAsync(root, target, cancellationToken) is { } lost)
        {
            return Plan.Refuse(lost);
        }

        return Plan.Of(async token =>
        {
            if (action.RefName is null)
            {
                await GitAsync(root, ["switch", "--detach", action.HeadAfter], token);
                return item;
            }

            if (branchSha is not null)
            {
                await GitAsync(root, ["switch", action.RefName], token);
                return item;
            }

            await GitAsync(root, ["switch", "-c", action.RefName, action.HeadAfter], token);
            if (item.Upstream is { } upstream)
            {
                await ReadAsync(root, ["branch", "--set-upstream-to=" + upstream, action.RefName], token, write: true);
            }

            return item;
        });
    }

    private static async Task<Plan> UndoCreateBranchAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        if (await BranchShaAsync(root, name, cancellationToken) is not { } sha)
        {
            return Plan.Refuse(F("Den Branch „{0}“ gibt es nicht mehr.", "The branch “{0}” no longer exists.", name));
        }

        if (sha != action.RefSha)
        {
            return Plan.Refuse(F("Der Branch „{0}“ zeigt inzwischen auf einen anderen Commit.", "The branch “{0}” points to another commit now.", name));
        }

        AccessPolicy.EnsureBranchChangeAllowed(name);
        var isCurrent = state.Branch == name;
        if (!isCurrent)
        {
            return Plan.Of(async token =>
            {
                await GitAsync(root, ["branch", "-D", name], token);
                return item with { WasCurrent = false };
            }, RepositoryChangeKind.Refs);
        }

        if (action.HeadBefore is null)
        {
            return Plan.Refuse(T("Vorher war ein Branch ohne Commit ausgecheckt: Dorthin geht es nicht zurück.", "Before, a branch without a commit was checked out: there is no way back to it."));
        }

        var back = action.BranchBefore is null ? action.HeadBefore : await BranchShaAsync(root, action.BranchBefore, cancellationToken);
        if (back is null)
        {
            return Plan.Refuse(F("Den Branch „{0}“ gibt es nicht mehr.", "The branch “{0}” no longer exists.", action.BranchBefore));
        }

        if (await LostChangesAsync(root, back, cancellationToken) is { } lost)
        {
            return Plan.Refuse(lost);
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, action.BranchBefore is not null ? ["switch", action.BranchBefore] : ["switch", "--detach", action.HeadBefore], token);
            await GitAsync(root, ["branch", "-D", name], token);
            return item with { WasCurrent = true };
        });
    }

    private static async Task<Plan> CreateBranchAgainAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        if (await BranchShaAsync(root, name, cancellationToken) is not null)
        {
            return Plan.Refuse(F("Es gibt schon wieder einen Branch „{0}“.", "There is a branch “{0}” again.", name));
        }

        if (action.RefSha is null || !await ObjectExistsAsync(root, action.RefSha, cancellationToken))
        {
            return Plan.Refuse(T("Den Commit des Branches gibt es nicht mehr.", "The branch's commit no longer exists."));
        }

        if (!item.WasCurrent)
        {
            return Plan.Of(async token =>
            {
                await GitAsync(root, ["branch", name, action.RefSha], token);
                return item;
            }, RepositoryChangeKind.Refs);
        }

        if (SameHead(state, action.HeadBefore, action.BranchBefore) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        if (await LostChangesAsync(root, action.RefSha, cancellationToken) is { } lost)
        {
            return Plan.Refuse(lost);
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, ["switch", "-c", name, action.RefSha], token);
            return item;
        });
    }

    private static async Task<Plan> RestoreBranchAsync(string root, Item item, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        if (await BranchShaAsync(root, name, cancellationToken) is not null)
        {
            return Plan.Refuse(F("Es gibt schon wieder einen Branch „{0}“.", "There is a branch “{0}” again.", name));
        }

        if (action.RefSha is null || !await ObjectExistsAsync(root, action.RefSha, cancellationToken))
        {
            return Plan.Refuse(T("Den Commit des Branches gibt es nicht mehr.", "The branch's commit no longer exists."));
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, ["branch", name, action.RefSha], token);
            if (action.OtherName is { Length: > 0 } upstream)
            {
                await ReadAsync(root, ["branch", "--set-upstream-to=" + upstream, name], token, write: true);
            }

            return item;
        }, RepositoryChangeKind.Refs);
    }

    private static async Task<Plan> DeleteBranchAgainAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        var sha = await BranchShaAsync(root, name, cancellationToken);
        if (sha is null)
        {
            return Plan.Refuse(F("Den Branch „{0}“ gibt es nicht mehr.", "The branch “{0}” no longer exists.", name));
        }

        if (sha != action.RefSha)
        {
            return Plan.Refuse(F("Der Branch „{0}“ zeigt inzwischen auf einen anderen Commit.", "The branch “{0}” points to another commit now.", name));
        }

        if (state.Branch == name)
        {
            return Plan.Refuse(F("„{0}“ ist gerade ausgecheckt.", "“{0}” is checked out right now.", name));
        }

        AccessPolicy.EnsureBranchChangeAllowed(name);
        return Plan.Of(async token =>
        {
            await GitAsync(root, ["branch", "-D", name], token);
            return item;
        }, RepositoryChangeKind.Refs);
    }

    private static async Task<Plan> RenameAsync(string root, Item item, string? from, string? to, CancellationToken cancellationToken)
    {
        if (from is null || to is null)
        {
            return Plan.Refuse(T("Das lässt sich nicht rückgängig machen.", "This cannot be undone."));
        }

        if (await BranchShaAsync(root, from, cancellationToken) is null)
        {
            return Plan.Refuse(F("Den Branch „{0}“ gibt es nicht mehr.", "The branch “{0}” no longer exists.", from));
        }

        if (await BranchShaAsync(root, to, cancellationToken) is not null)
        {
            return Plan.Refuse(F("Es gibt schon einen Branch „{0}“.", "There already is a branch “{0}”.", to));
        }

        AccessPolicy.EnsureBranchChangeAllowed(from);
        return Plan.Of(async token =>
        {
            await GitAsync(root, ["branch", "-m", from, to], token);
            return item;
        }, RepositoryChangeKind.Refs);
    }

    private static async Task<Plan> DeleteCreatedTagAsync(string root, Item item, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        var tagObject = await ReadAsync(root, ["rev-parse", "--verify", "-q", "refs/tags/" + name], cancellationToken);
        if (!tagObject.Succeeded)
        {
            return Plan.Refuse(F("Den Tag „{0}“ gibt es nicht mehr.", "The tag “{0}” no longer exists.", name));
        }

        var commit = await ReadAsync(root, ["rev-parse", "--verify", "-q", $"refs/tags/{name}^{{commit}}"], cancellationToken);
        if (!commit.Succeeded || commit.Output.Trim() != action.RefSha)
        {
            return Plan.Refuse(F("Der Tag „{0}“ zeigt inzwischen auf einen anderen Commit.", "The tag “{0}” points to another commit now.", name));
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, ["tag", "-d", name], token);
            return item with { TagObject = tagObject.Output.Trim() };
        }, RepositoryChangeKind.Refs);
    }

    private static async Task<Plan> RestoreCreatedTagAsync(string root, Item item, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        if (await TagExistsAsync(root, name, cancellationToken))
        {
            return Plan.Refuse(F("Es gibt schon wieder einen Tag „{0}“.", "There is a tag “{0}” again.", name));
        }

        if (item.TagObject is { } tagObject && await ObjectExistsAsync(root, tagObject, cancellationToken))
        {
            return Plan.Of(async token =>
            {
                await GitAsync(root, ["update-ref", "refs/tags/" + name, tagObject, ""], token);
                return item;
            }, RepositoryChangeKind.Refs);
        }

        if (action.RefSha is null || !await ObjectExistsAsync(root, action.RefSha, cancellationToken))
        {
            return Plan.Refuse(T("Den Commit des Tags gibt es nicht mehr.", "The tag's commit no longer exists."));
        }

        return Plan.Of(async token =>
        {
            if (action.TagMessage is { } message)
            {
                await GitAsync(root, ["tag", "-a", "-F", "-", name, action.RefSha], token, message + "\n");
            }
            else
            {
                await GitAsync(root, ["tag", name, action.RefSha], token);
            }

            return item;
        }, RepositoryChangeKind.Refs);
    }

    private static async Task<Plan> RestoreDeletedTagAsync(string root, Item item, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        if (await TagExistsAsync(root, name, cancellationToken))
        {
            return Plan.Refuse(F("Es gibt schon wieder einen Tag „{0}“.", "There is a tag “{0}” again.", name));
        }

        if (action.RefSha is null || !await ObjectExistsAsync(root, action.RefSha, cancellationToken))
        {
            return Plan.Refuse(F("Den Tag „{0}“ gibt es nicht mehr im Repository (aufgeräumt).", "The tag “{0}” no longer exists in the repository (cleaned up).", name));
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, ["update-ref", "refs/tags/" + name, action.RefSha, ""], token);
            return item;
        }, RepositoryChangeKind.Refs);
    }

    private static async Task<Plan> DeleteTagAgainAsync(string root, Item item, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var name = action.RefName ?? "";
        var current = await ReadAsync(root, ["rev-parse", "--verify", "-q", "refs/tags/" + name], cancellationToken);
        if (!current.Succeeded)
        {
            return Plan.Refuse(F("Den Tag „{0}“ gibt es nicht mehr.", "The tag “{0}” no longer exists.", name));
        }

        if (current.Output.Trim() != action.RefSha)
        {
            return Plan.Refuse(F("Der Tag „{0}“ zeigt inzwischen auf einen anderen Commit.", "The tag “{0}” points to another commit now.", name));
        }

        return Plan.Of(async token =>
        {
            await GitAsync(root, ["tag", "-d", name], token);
            return item;
        }, RepositoryChangeKind.Refs);
    }

    /// <summary>Reset, merge, rebase, cherry-pick, revert: the branch moves back to HeadBefore (undo) or forward to HeadAfter (redo).</summary>
    private static async Task<Plan> MoveHeadAsync(string root, Item item, RepositoryState state, bool redo, string mode, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var expected = redo ? action.HeadBefore : action.HeadAfter;
        var target = redo ? action.HeadAfter : action.HeadBefore;
        if (SameHead(state, expected, action.BranchBefore) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        if (target is null || !await ObjectExistsAsync(root, target, cancellationToken))
        {
            return Plan.Refuse(T("Den Commit von damals gibt es nicht mehr.", "The commit of back then no longer exists."));
        }

        if (mode == "keep" && await LostChangesAsync(root, target, cancellationToken) is { } lost)
        {
            return Plan.Refuse(lost);
        }

        if (mode == "mixed" && await LostStagingAsync(root, cancellationToken) is { } unstaged)
        {
            return Plan.Refuse(unstaged);
        }

        await EnsureMoveAllowedAsync(root, state.Branch, target, cancellationToken);
        return Plan.Of(async token =>
        {
            await GitAsync(root, ["reset", "-q", "--" + mode, target], token);
            return item;
        });
    }

    /// <summary>Soft and mixed come back with the same mode (exactly as before); hard and keep with --keep (no local change is lost).</summary>
    private static string ResetModeOf(string? recorded) => recorded switch
    {
        "soft" => "soft",
        "mixed" => "mixed",
        _ => "keep",
    };

    private static async Task<Plan> PopStashAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        var top = await ReadAsync(root, ["rev-parse", "--verify", "-q", "refs/stash"], cancellationToken);
        if (!top.Succeeded || top.Output.Trim() != action.RefSha)
        {
            return Plan.Refuse(T("Der Stash ist nicht mehr der oberste (oder es gibt ihn nicht mehr).", "The stash is no longer the top one (or it no longer exists)."));
        }

        if (SameHead(state, action.HeadAfter, action.BranchBefore) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        var local = await ReadAsync(root, ["status", "--porcelain", "--untracked-files=no"], cancellationToken);
        if (local.Output.Trim().Length > 0)
        {
            return Plan.Refuse(T("Es gibt inzwischen lokale Änderungen: Der Stash ließe sich nicht sicher zurückholen. Committe oder stashe sie zuerst.", "There are local changes now: the stash could not be brought back safely. Commit or stash them first."));
        }

        return Plan.Of(async token =>
        {
            var subject = (await ReadAsync(root, ["log", "-1", "--format=%s", action.RefSha!], token)).Output.Trim();
            var untracked = (await ReadAsync(root, ["rev-parse", "--verify", "-q", action.RefSha + "^3"], token)).Succeeded;
            await GitAsync(root, ["stash", "pop", "--index", "-q"], token);
            return item with { StashMessage = StashMessageOf(subject), StashUntracked = untracked };
        });
    }

    private static async Task<Plan> StashAgainAsync(string root, Item item, RepositoryState state, CancellationToken cancellationToken)
    {
        var action = item.Action;
        if (SameHead(state, action.HeadBefore, action.BranchBefore) is { } moved)
        {
            return Plan.Refuse(moved);
        }

        var local = await ReadAsync(root, ["status", "--porcelain", item.StashUntracked ? "--untracked-files=all" : "--untracked-files=no"], cancellationToken);
        if (local.Output.Trim().Length == 0)
        {
            return Plan.Refuse(T("Es gibt keine Änderungen mehr, die gestasht werden könnten.", "There are no changes left that could be stashed."));
        }

        return Plan.Of(async token =>
        {
            var arguments = new List<string> { "stash", "push", "-q" };
            if (item.StashUntracked)
            {
                arguments.Add("--include-untracked");
            }

            if (item.StashMessage is { Length: > 0 } message)
            {
                arguments.AddRange(["-m", message]);
            }

            await GitAsync(root, arguments, token);
            var sha = await ReadAsync(root, ["rev-parse", "--verify", "-q", "refs/stash"], token);
            return item with { Action = action with { RefSha = sha.Succeeded ? sha.Output.Trim() : action.RefSha } };
        });
    }

    /// <summary>"On main: message" → "message"; git's own "WIP on main: …" → null (git writes it again).</summary>
    internal static string? StashMessageOf(string subject)
    {
        if (!subject.StartsWith("On ", StringComparison.Ordinal))
        {
            return null;
        }

        var colon = subject.IndexOf(": ", StringComparison.Ordinal);
        return colon < 0 ? null : subject[(colon + 2)..];
    }

    // ---- checks ----------------------------------------------------------------------------------------------------

    private static string? SameHead(RepositoryState state, string? expectedHead, string? expectedBranch)
    {
        if (!string.Equals(state.Head, expectedHead, StringComparison.Ordinal))
        {
            return T("HEAD hat sich seitdem bewegt: Es gibt neuere Änderungen, die zuerst rückgängig gemacht werden müssten.", "HEAD has moved since: there are newer changes that would have to be undone first.");
        }

        if (!string.Equals(state.Branch, expectedBranch, StringComparison.Ordinal))
        {
            return expectedBranch is null
                ? T("Inzwischen ist ein Branch ausgecheckt.", "A branch is checked out now.")
                : F("Inzwischen ist nicht mehr „{0}“ ausgecheckt.", "“{0}” is no longer checked out.", expectedBranch);
        }

        return null;
    }

    /// <summary>
    /// Local changes (staged, unstaged, untracked) in files that differ between HEAD and <paramref name="target"/> would be overwritten:
    /// the German reason, else null.
    /// </summary>
    private static async Task<string?> LostChangesAsync(string root, string target, CancellationToken cancellationToken)
    {
        var differing = await ReadAsync(root, ["diff", "--name-only", "-z", "--no-renames", "HEAD", target, "--"], cancellationToken);
        if (!differing.Succeeded || differing.Output.Length == 0)
        {
            return null;
        }

        var tracked = ReadAsync(root, ["diff", "--name-only", "-z", "--no-renames", "HEAD", "--"], cancellationToken);
        var untracked = ReadAsync(root, ["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken);
        await Task.WhenAll(tracked, untracked);
        var local = new HashSet<string>(Split(tracked.Result.Output).Concat(Split(untracked.Result.Output)), StringComparer.Ordinal);
        var lost = Split(differing.Output).Where(local.Contains).ToList();
        if (lost.Count == 0)
        {
            return null;
        }

        var names = string.Join(", ", lost.Take(3).Select(path => F("„{0}“", "“{0}”", path))) + (lost.Count > 3 ? F(" und {0} weitere", " and {0} more", lost.Count - 3) : "");
        return F("Lokale Änderungen in {0} gingen verloren. Committe oder stashe sie zuerst.", "Local changes in {0} would be lost. Commit or stash them first.", names);
    }

    /// <summary>
    /// A mixed reset replaces the whole index. Right after the recorded reset the index was HEAD's tree, so what is staged now was staged since;
    /// it is lost only where the staged content is in neither HEAD nor the working tree (a file staged and changed again, staged hunks or
    /// lines): the German reason, else null.
    /// </summary>
    private static async Task<string?> LostStagingAsync(string root, CancellationToken cancellationToken)
    {
        var staged = ReadAsync(root, ["diff", "--cached", "--name-only", "-z", "--no-renames", "HEAD", "--"], cancellationToken);
        var unstaged = ReadAsync(root, ["diff", "--name-only", "-z", "--no-renames", "--"], cancellationToken);
        await Task.WhenAll(staged, unstaged);
        var changedAgain = new HashSet<string>(Split(unstaged.Result.Output), StringComparer.Ordinal);
        var lost = Split(staged.Result.Output).Where(changedAgain.Contains).ToList();
        if (lost.Count == 0)
        {
            return null;
        }

        var names = string.Join(", ", lost.Take(3).Select(path => F("„{0}“", "“{0}”", path))) + (lost.Count > 3 ? F(" und {0} weitere", " and {0} more", lost.Count - 3) : "");
        return F("Vorgemerkte Änderungen in {0} gingen verloren (sie stehen so weder im Commit noch in der Datei). Committe sie oder nimm sie zuerst zurück.", "Staged changes in {0} would be lost (they are in neither the commit nor the file). Commit or unstage them first.", names);
    }

    private static IEnumerable<string> Split(string output) => output.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A protected branch must keep the commits of its upstream (like GitService.ResetAsync).</summary>
    private static async Task EnsureMoveAllowedAsync(string root, string? branch, string target, CancellationToken cancellationToken)
    {
        if (branch is null || !AccessPolicy.IsBranchProtected(branch))
        {
            return;
        }

        var upstream = await ReadAsync(root, ["rev-parse", "--verify", "-q", branch + "@{upstream}"], cancellationToken);
        if (!upstream.Succeeded)
        {
            return;
        }

        var keeps = await ReadAsync(root, ["merge-base", "--is-ancestor", upstream.Output.Trim(), target], cancellationToken);
        if (!keeps.Succeeded)
        {
            AccessPolicy.EnsureBranchChangeAllowed(branch);
        }
    }

    // ---- git -------------------------------------------------------------------------------------------------------

    private static async Task<RepositoryState> ReadStateAsync(string root, CancellationToken cancellationToken)
    {
        var head = GitService.HeadShaAsync(root, cancellationToken);
        var branch = GitService.CurrentBranchAsync(root, cancellationToken);
        var gitDir = GitService.GitDirAsync(root, cancellationToken);
        await Task.WhenAll((Task)head, branch, gitDir);
        return new RepositoryState(head.Result, branch.Result, GitService.ReadOperation(gitDir.Result).Operation);
    }

    private static async Task<string?> BranchShaAsync(string root, string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var result = await ReadAsync(root, ["rev-parse", "--verify", "-q", "refs/heads/" + name], cancellationToken);
        return result.Succeeded ? result.Output.Trim() : null;
    }

    private static async Task<bool> TagExistsAsync(string root, string name, CancellationToken cancellationToken) =>
        (await ReadAsync(root, ["show-ref", "--verify", "--quiet", "refs/tags/" + name], cancellationToken)).Succeeded;

    private static async Task<bool> ObjectExistsAsync(string root, string sha, CancellationToken cancellationToken) =>
        (await ReadAsync(root, ["cat-file", "-e", sha], cancellationToken)).Succeeded;

    private static Task<GitResult> ReadAsync(string root, IReadOnlyList<string> arguments, CancellationToken cancellationToken, bool write = false) =>
        GitCli.RunAsync(root, arguments, write ? new GitRunOptions { Check = false } : ReadOptions, cancellationToken);

    private static Task<GitResult> GitAsync(string root, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? input = null) =>
        GitCli.RunAsync(root, arguments, new GitRunOptions { Input = input }, cancellationToken);

    // ---- types -----------------------------------------------------------------------------------------------------

    private sealed class History
    {
        public List<Item> Undo { get; } = [];

        public List<Item> Redo { get; } = [];

        /// <summary>Counts the recorded actions (Move sees whether one came while an undo/redo ran).</summary>
        public long Version { get; set; }
    }

    /// <summary>One remembered action, with what undo learned for its redo.</summary>
    private sealed record Item(UndoAction Action, DateTimeOffset When)
    {
        /// <summary>Checkout: the upstream of the tracking branch undo deleted.</summary>
        public string? Upstream { get; init; }

        /// <summary>CreateBranch: the branch was checked out when undo deleted it.</summary>
        public bool WasCurrent { get; init; }

        /// <summary>CreateTag: the tag object undo deleted (an annotated tag comes back as it was).</summary>
        public string? TagObject { get; init; }

        /// <summary>Stash: the message and whether untracked files were in it (for stashing again).</summary>
        public string? StashMessage { get; init; }

        public bool StashUntracked { get; init; }
    }

    private sealed record RepositoryState(string? Head, string? Branch, RepositoryOperation Operation);

    private sealed record Plan(string? Reason, Func<CancellationToken, Task<Item>>? Run, RepositoryChangeKind Kind)
    {
        public static Plan Refuse(string reason) => new(reason, null, RepositoryChangeKind.All);

        public static Plan Of(Func<CancellationToken, Task<Item>> run, RepositoryChangeKind kind = RepositoryChangeKind.All) => new(null, run, kind);
    }

    private sealed class Scope(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose()
        {
            Interlocked.Exchange(ref _end, null)?.Invoke();
        }
    }
}
