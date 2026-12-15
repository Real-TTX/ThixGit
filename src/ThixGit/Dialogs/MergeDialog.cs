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
        : base(root, "Branch mergen", $"Holt die Commits eines Branches in „{current}“. Gibt es Konflikte, löst du sie im Tab „Änderungen“.")
    {
        Current = current;
        AutomationProperties.SetName(BranchBox, "Branch");
        AutomationProperties.SetName(ModeBox, "Art des Merges");
        BranchBox.ItemsSource = branches;
        BranchBox.SelectedItem = suggested is not null && branches.Contains(suggested) ? suggested : branches.FirstOrDefault();
        ModeBox.ItemsSource = new[] { "Fast-Forward, wenn möglich", "Nur Fast-Forward", "Immer einen Merge-Commit" };
        ModeBox.SelectedIndex = 0;
        AddField("Branch", BranchBox, "source");
        AddField("Art", ModeBox, "mode");
        SetAccept("merge-cells", "Mergen");
        FirstFocus = BranchBox;
        if (branches.Count == 0)
        {
            Message.Show("Es gibt keinen anderen Branch zum Mergen.", InfoSeverity.Info);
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
            throw new BusinessException("Bitte wähle einen Branch.", "source");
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
