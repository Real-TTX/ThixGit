using Avalonia.Automation;
using Avalonia.Controls;
using ThixGit.Controls;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Dialogs;

/// <summary>
/// "Merge …" of the toolbar: which branch (local or remote) goes into the current one, and whether git may only fast-forward or must always
/// write a merge commit. Gives a <see cref="MergeRequest"/>; the view merges (conflicts take the tab Änderungen).
/// </summary>
public sealed class MergeDialog : RepositoryDialog
{
    public MergeDialog(string root, string current, IReadOnlyList<string> branches, string? suggested = null)
        : base(root, T("Branch mergen", "Merge branch"), F("Holt die Commits eines Branches in „{0}“. Gibt es Konflikte, löst du sie im Tab „Änderungen“.", "Brings the commits of a branch into “{0}”. If there are conflicts, you resolve them in the “Changes” tab.", current))
    {
        Current = current;
        AutomationProperties.SetName(BranchBox, "Branch");
        AutomationProperties.SetName(ModeBox, T("Art des Merges", "Kind of merge"));
        BranchBox.ItemsSource = branches;
        BranchBox.SelectedItem = suggested is not null && branches.Contains(suggested) ? suggested : branches.FirstOrDefault();
        ModeBox.ItemsSource = new[] { T("Fast-Forward, wenn möglich", "Fast-forward if possible"), T("Nur Fast-Forward", "Fast-forward only"), T("Immer einen Merge-Commit", "Always a merge commit") };
        ModeBox.SelectedIndex = 0;
        AddField("Branch", BranchBox, "source");
        AddField(T("Art", "Kind"), ModeBox, "mode");
        SetAccept("merge-cells", T("Mergen", "Merge"));
        FirstFocus = BranchBox;
        if (branches.Count == 0)
        {
            Message.Show(T("Es gibt keinen anderen Branch zum Mergen.", "There is no other branch to merge."), InfoSeverity.Info);
            AcceptButton.IsEnabled = false;
        }
    }

    public string Current { get; }

    public ComboBox BranchBox { get; } = new() { MinWidth = 300 };

    public ComboBox ModeBox { get; } = new() { MinWidth = 300 };

    /// <summary>What to merge (after <see cref="RepositoryDialog.AcceptAsync"/>).</summary>
    public MergeRequest? Request { get; private set; }

    protected override Task<bool> RunAsync()
    {
        if (BranchBox.SelectedItem is not string source)
        {
            throw new BusinessException(T("Bitte wähle einen Branch.", "Please choose a branch."), "source");
        }

        var mode = ModeBox.SelectedIndex switch
        {
            1 => FastForwardMode.Only,
            2 => FastForwardMode.Never,
            _ => FastForwardMode.Auto,
        };
        Request = new MergeRequest(source, mode);
        return Task.FromResult(true);
    }
}
