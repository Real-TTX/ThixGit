using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Dialogs;

/// <summary>
/// "Push": the remote, the local branch and the name on the remote, "Als Upstream setzen", and "Erzwingen (mit Lease)" with its warning –
/// hidden when a policy forbids force pushes or the branch is protected. Gives a <see cref="PushRequest"/>; the view pushes (with progress)
/// and asks once more before a force push.
/// </summary>
public sealed class PushDialog : RepositoryDialog
{
    private readonly InfoBar _forceWarning = new();

    public PushDialog(string root, IReadOnlyList<string> remotes, string branch, string? upstream)
        : base(root, "Push", F("Schickt die Commits von „{0}“ an ein Remote.", "Sends the commits of “{0}” to a remote.", branch))
    {
        Branch = branch;
        AutomationProperties.SetName(RemoteBox, "Remote");
        AutomationProperties.SetName(RemoteBranchBox, T("Branch auf dem Remote", "Branch on the remote"));
        var (upstreamRemote, upstreamBranch) = SplitUpstream(upstream, remotes);
        RemoteBox.ItemsSource = remotes;
        RemoteBox.SelectedItem = upstreamRemote ?? remotes.FirstOrDefault(remote => remote == "origin") ?? remotes.FirstOrDefault();
        RemoteBranchBox.Text = upstreamBranch ?? branch;
        AddField("Remote", RemoteBox, "remote");
        AddField("Branch", new TextBlock { Text = branch, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, "branch");
        AddField(T("Name auf dem Remote", "Name on the remote"), RemoteBranchBox, "remoteBranch");
        UpstreamBox.IsChecked = upstream is null;
        Add(UpstreamBox);
        ForceBox.IsVisible = !AccessPolicy.IsForcePushDisabled && !AccessPolicy.IsBranchProtected(branch);
        Add(ForceBox);
        _forceWarning.Margin = new Thickness(0, 0, 0, 12);
        Add(_forceWarning);
        ForceBox.IsCheckedChanged += (_, _) => ShowForce();
        SetAccept("upload", "Push");
        FirstFocus = RemoteBox;
        if (remotes.Count == 0)
        {
            Message.Show(T("Dieses Repository hat noch kein Remote.", "This repository has no remote yet."), InfoSeverity.Warning);
            AcceptButton.IsEnabled = false;
        }
    }

    public string Branch { get; }

    public ComboBox RemoteBox { get; } = new() { MinWidth = 220 };

    public TextBox RemoteBranchBox { get; } = FormFields.TextBox();

    public CheckBox UpstreamBox { get; } = Check(T("Als Upstream setzen (Pull und Push merken sich das Remote)", "Set as upstream (pull and push remember the remote)"), false);

    public CheckBox ForceBox { get; } = Check(T("Erzwingen (mit Lease)", "Force (with lease)"), false);

    /// <summary>What to push (after <see cref="RepositoryDialog.AcceptAsync"/>).</summary>
    public PushRequest? Request { get; private set; }

    private void ShowForce()
    {
        if (ForceBox.IsChecked == true)
        {
            _forceWarning.Show(T("Erzwingen überschreibt den Branch auf dem Remote mit deinem Stand. „Mit Lease“ bricht ab, wenn dort inzwischen "
                               + "jemand anderes etwas gepusht hat – trotzdem gehen Commits verloren, die nur dort liegen.",
                               "Force overwrites the branch on the remote with your state. “With lease” stops if someone else has pushed there "
                               + "in the meantime – still, commits that exist only there are lost."), InfoSeverity.Warning);
            SetAccept("upload", T("Erzwungen pushen", "Force push"), destructive: true);
        }
        else
        {
            _forceWarning.Hide();
            SetAccept("upload", "Push");
        }
    }

    protected override Task<bool> RunAsync()
    {
        if (RemoteBox.SelectedItem is not string remote)
        {
            throw new BusinessException(T("Bitte wähle ein Remote.", "Please choose a remote."), "remote");
        }

        var remoteBranch = (RemoteBranchBox.Text ?? "").Trim();
        if (remoteBranch.Length == 0)
        {
            throw new BusinessException(T("Bitte gib den Namen auf dem Remote an.", "Please enter the name on the remote."), "remoteBranch");
        }

        Request = new PushRequest(remote, Branch, remoteBranch == Branch ? null : remoteBranch, UpstreamBox.IsChecked == true,
            ForceWithLease: ForceBox.IsVisible && ForceBox.IsChecked == true);
        return Task.FromResult(true);
    }

    /// <summary>"origin/feature/x" → ("origin", "feature/x") when origin is a remote.</summary>
    private static (string? Remote, string? Branch) SplitUpstream(string? upstream, IReadOnlyList<string> remotes)
    {
        if (upstream is null)
        {
            return (null, null);
        }

        var remote = remotes.OrderByDescending(name => name.Length).FirstOrDefault(name => upstream.StartsWith(name + "/", StringComparison.Ordinal));
        return remote is null ? (null, null) : (remote, upstream[(remote.Length + 1)..]);
    }
}
