using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>The interactive rebase against real git: the plan, reorder, squash (combined or own message), fixup, reword, drop, edit, and what is refused.</summary>
public sealed class GitEngineRebaseTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    /// <summary>Base + four commits A, B, C, D (each adds its own file).</summary>
    private (string Base, IReadOnlyList<RebaseStep> Plan) FourCommits()
    {
        var start = _repo.Commit("Basis", ("basis.txt", "b\n"));
        foreach (var name in new[] { "A", "B", "C", "D" })
        {
            _repo.Commit($"Commit {name}", ($"{name}.txt", $"{name}\n"));
        }

        return (start, GitService.RebasePlanAsync(_repo.Root, start).GetAwaiter().GetResult());
    }

    private async Task<IReadOnlyList<CommitInfo>> History(int count) =>
        await GitService.LogAsync(_repo.Root, new LogQuery { AllRefs = false, Count = count });

    [Fact]
    public async Task The_plan_lists_the_commits_oldest_first()
    {
        var (_, plan) = FourCommits();
        Assert.Equal(["Commit A", "Commit B", "Commit C", "Commit D"], plan.Select(step => step.Subject));
        Assert.All(plan, step => Assert.Equal(RebaseAction.Pick, step.Action));
        Assert.Equal((await History(4)).Select(commit => commit.Sha).Reverse(), plan.Select(step => step.Sha));
    }

    [Fact]
    public async Task Reorder_and_drop()
    {
        var (start, plan) = FourCommits();
        var steps = new[] { plan[3], plan[0], plan[2] with { Action = RebaseAction.Drop }, plan[1] };

        var result = await GitService.InteractiveRebaseAsync(_repo.Root, start, steps);

        Assert.True(result.Success);
        Assert.Equal(_repo.Head(), result.NewHeadSha);
        Assert.Equal(["Commit B", "Commit A", "Commit D", "Basis"], (await History(4)).Select(commit => commit.Subject));
        Assert.False(_repo.Exists("C.txt"));
        Assert.Equal(RepositoryOperation.None, _repo.Status().Operation);
    }

    [Fact]
    public async Task Squash_combines_messages_or_takes_its_own_and_fixup_keeps_the_first()
    {
        var (start, plan) = FourCommits();
        var steps = new[] { plan[0], plan[1] with { Action = RebaseAction.Squash }, plan[2], plan[3] with { Action = RebaseAction.Fixup } };
        Assert.True((await GitService.InteractiveRebaseAsync(_repo.Root, start, steps)).Success);
        var history = await History(3);
        Assert.Equal(["Commit C", "Commit A", "Basis"], history.Select(commit => commit.Subject));
        Assert.Contains("Commit B", history[1].Body); // the combined message, comments stripped
        Assert.DoesNotContain("#", history[1].Body);
        Assert.Equal("", history[0].Body);
        Assert.True(_repo.Exists("D.txt"));

        var newPlan = await GitService.RebasePlanAsync(_repo.Root, start);
        var own = new[] { newPlan[0], newPlan[1] with { Action = RebaseAction.Squash, NewMessage = "Alles in einem\n\nmit Text" } };
        Assert.True((await GitService.InteractiveRebaseAsync(_repo.Root, start, own)).Success);
        var single = await History(2);
        Assert.Equal(("Alles in einem", "mit Text", start), (single[0].Subject, single[0].Body, single[1].Sha));
    }

    [Fact]
    public async Task Reword_changes_only_the_message()
    {
        var (start, plan) = FourCommits();
        var tree = _repo.Git("rev-parse", "HEAD^{tree}").Trim();
        var steps = plan.Select(step => step.Subject == "Commit B" ? step with { Action = RebaseAction.Reword, NewMessage = "B mit „neuer“ Nachricht\n\nÜmlaute & 'Quotes'" } : step).ToList();

        Assert.True((await GitService.InteractiveRebaseAsync(_repo.Root, start, steps)).Success);

        var history = await History(4);
        Assert.Equal(["Commit D", "Commit C", "B mit „neuer“ Nachricht", "Commit A"], history.Select(commit => commit.Subject));
        Assert.Equal("Ümlaute & 'Quotes'", history[2].Body);
        Assert.Equal(tree, _repo.Git("rev-parse", "HEAD^{tree}").Trim());
    }

    [Fact]
    public async Task Edit_stops_and_continue_finishes()
    {
        var (start, plan) = FourCommits();
        var steps = plan.Select((step, index) => index == 1 ? step with { Action = RebaseAction.Edit } : step).ToList();

        var stopped = await GitService.InteractiveRebaseAsync(_repo.Root, start, steps);

        Assert.Equal((true, false), (stopped.Success, stopped.HasConflicts));
        Assert.Equal((RepositoryOperation.RebaseInteractive, "2/4"), (_repo.Status().Operation, _repo.Status().OperationDetail));
        _repo.Write("B.txt", "B bearbeitet\n");
        await GitService.StageAllAsync(_repo.Root);
        await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Commit B (bearbeitet)", Amend: true));
        var finished = await GitService.ContinueAsync(_repo.Root);
        Assert.True(finished.Success);
        Assert.Equal(["Commit D", "Commit C", "Commit B (bearbeitet)", "Commit A"], (await History(4)).Select(commit => commit.Subject));
    }

    [Fact]
    public async Task A_conflict_stops_the_rebase_and_reword_still_happens_after_continue()
    {
        var start = _repo.Commit("Basis", ("a.txt", "0\n"));
        var one = _repo.Commit("Eins", ("a.txt", "1\n"));
        var two = _repo.Commit("Zwei", ("a.txt", "2\n"));
        var steps = new[] { new RebaseStep(RebaseAction.Reword, two, "Zwei", "Zwei zuerst"), new RebaseStep(RebaseAction.Pick, one, "Eins") };

        var result = await GitService.InteractiveRebaseAsync(_repo.Root, start, steps);
        Assert.True(result.HasConflicts);
        _repo.Write("a.txt", "2\n");
        await GitService.MarkResolvedAsync(_repo.Root, "a.txt");
        var next = await GitService.ContinueAsync(_repo.Root);
        Assert.True(next.HasConflicts); // "Eins" on top conflicts as well
        _repo.Write("a.txt", "1\n");
        await GitService.MarkResolvedAsync(_repo.Root, "a.txt");
        Assert.True((await GitService.ContinueAsync(_repo.Root)).Success);
        Assert.Equal(["Eins", "Zwei zuerst", "Basis"], (await History(3)).Select(commit => commit.Subject));
    }

    [Fact]
    public async Task Refused_bases_dirty_trees_merges_and_incomplete_lists()
    {
        var (start, plan) = FourCommits();
        Assert.Equal("baseSha", (await Assert.ThrowsAsync<BusinessException>(() => GitService.InteractiveRebaseAsync(_repo.Root, "HEAD", plan))).Field); // nothing after HEAD
        Assert.Equal("steps", (await Assert.ThrowsAsync<BusinessException>(() => GitService.InteractiveRebaseAsync(_repo.Root, start, plan.Take(3).ToList()))).Field);

        _repo.Git("switch", "-c", "anderswo", start);
        var elsewhere = _repo.Commit("Anderswo", ("x.txt", "x\n"));
        _repo.Git("switch", "main");
        Assert.Contains("kein Vorgänger", (await Assert.ThrowsAsync<BusinessException>(() => GitService.InteractiveRebaseAsync(_repo.Root, elsewhere, plan))).Message);

        _repo.Write("A.txt", "geändert\n");
        Assert.Contains("nicht committete", (await Assert.ThrowsAsync<BusinessException>(() => GitService.InteractiveRebaseAsync(_repo.Root, start, plan))).Message);
        await GitService.DiscardAsync(_repo.Root, ["A.txt"]);

        _repo.Git("merge", "--no-ff", "--no-edit", "anderswo");
        Assert.Contains("Merges", (await Assert.ThrowsAsync<BusinessException>(() => GitService.RebasePlanAsync(_repo.Root, start))).Message);
    }
}
