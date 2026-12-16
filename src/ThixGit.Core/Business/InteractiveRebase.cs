using System.Text;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The parts of an interactive rebase that ThixGit writes itself (GitService.InteractiveRebaseAsync runs it).
///
/// The todo list: ThixGit writes git's todo (pick / edit / squash / fixup / drop &lt;sha&gt; &lt;subject&gt;) into a plan file, and
/// GIT_SEQUENCE_EDITOR copies it over the todo git prepared:
///   - in the app: "'&lt;ThixGit executable&gt;' --sequence-editor '&lt;plan&gt;'" – Program.cs handles that mode first of all, before Avalonia
///     (<see cref="RunSequenceEditor"/>), so it needs nothing of the system;
///   - elsewhere (tests: the executable is the test host): "cp '&lt;plan&gt;'" – git runs editors through sh, which appends the todo path.
///   <see cref="SequenceEditorOverride"/> replaces both.
/// New messages (reword, a squash with a message of its own): "exec '&lt;git&gt;' rev-parse HEAD &gt; '&lt;file&gt;.head'" before the group, "pick",
/// and after the commit (after the last squash/fixup of a group) "exec read before &lt; '&lt;file&gt;.head'; test "$('&lt;git&gt;' rev-parse HEAD)" =
/// "$before" || '&lt;git&gt;' commit --amend --only --allow-empty -F '&lt;file&gt;'" – the amend only when the group committed something (a pick
/// skipped after a conflict leaves HEAD where it was, and the commit before must keep its message). The message files stay in
/// &lt;data&gt;/temp/rebase/&lt;id&gt; while git may still need them (a conflict stops the rebase before the exec line); folders older than a week
/// go at the next interactive rebase.
/// Squash without a message: git combines the messages (GIT_EDITOR=":" – the no-op editor git does not even start – keeps its template, comments stripped); fixup keeps the first.
/// </summary>
public static class InteractiveRebase
{
    public const string SequenceEditorArgument = "--sequence-editor";

    /// <summary>Tests: the sequence editor command for a plan file (git appends the todo path).</summary>
    public static Func<string, string>? SequenceEditorOverride { get; set; }

    private static string WorkFolder => Path.Combine(AppPaths.TempDirectory, "rebase");

    /// <summary>
    /// "ThixGit --sequence-editor &lt;plan&gt; &lt;todo&gt;": copies the plan over git's todo file (the last argument). Returns the exit code
    /// (0 = done; git aborts the rebase on anything else).
    /// </summary>
    public static int RunSequenceEditor(string[] args)
    {
        var position = Array.IndexOf(args, SequenceEditorArgument);
        if (position < 0 || args.Length < position + 3)
        {
            return 2;
        }

        try
        {
            File.Copy(args[position + 1], args[^1], overwrite: true);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"ThixGit: the todo list could not be written ({exception.Message})");
            return 1;
        }
    }

    /// <summary>The command for GIT_SEQUENCE_EDITOR (see the class comment).</summary>
    public static string SequenceEditorCommand(string planFile)
    {
        if (SequenceEditorOverride is { } custom)
        {
            return custom(planFile);
        }

        var executable = Environment.ProcessPath;
        if (executable is not null && Path.GetFileNameWithoutExtension(executable).Equals(AppInfo.ProductName, StringComparison.OrdinalIgnoreCase))
        {
            return $"{ShellQuote(executable)} {SequenceEditorArgument} {ShellQuote(planFile)}";
        }

        return $"cp {ShellQuote(planFile)}";
    }

    /// <summary>A word for sh: single quotes ('…'\''…'), forward slashes (Windows programs take them, sh keeps backslashes only in quotes).</summary>
    public static string ShellQuote(string value) => "'" + value.Replace('\\', '/').Replace("'", "'\\''") + "'";

    /// <summary>
    /// Checks the steps against the commits of the range (oldest first): every commit once, no squash/fixup without a commit before it,
    /// only known shas.
    /// </summary>
    public static void Validate(IReadOnlyList<RebaseStep> steps, IReadOnlyList<string> rangeShas)
    {
        if (steps.Count == 0)
        {
            throw new BusinessException(T("Die Liste des interaktiven Rebase ist leer.", "The interactive rebase list is empty."), "steps");
        }

        var known = rangeShas.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            var sha = rangeShas.FirstOrDefault(candidate => candidate.StartsWith(step.Sha, StringComparison.OrdinalIgnoreCase) && step.Sha.Length >= 4);
            if (sha is null || !known.Contains(sha))
            {
                throw new BusinessException(F("Der Commit {0} gehört nicht zu den Commits dieses Rebase.", "Commit {0} is not one of this rebase's commits.", Short(step.Sha)), "steps");
            }

            if (!seen.Add(sha))
            {
                throw new BusinessException(F("Der Commit {0} steht mehrmals in der Liste.", "Commit {0} is in the list more than once.", Short(step.Sha)), "steps");
            }
        }

        if (seen.Count != known.Count)
        {
            throw new BusinessException(T("Die Liste muss jeden Commit des Rebase genau einmal enthalten (zum Weglassen: „Verwerfen“).", "The list must contain every commit of the rebase exactly once (to leave one out: “Discard”)."), "steps");
        }

        var first = steps.FirstOrDefault(step => step.Action != RebaseAction.Drop);
        if (first is { Action: RebaseAction.Squash or RebaseAction.Fixup })
        {
            throw new BusinessException(T("Der erste Commit kann nicht mit einem vorherigen zusammengefasst werden.", "The first commit cannot be squashed into a previous one."), "steps");
        }

        foreach (var step in steps.Where(step => step.Action == RebaseAction.Reword))
        {
            if (step.NewMessage is not null && step.NewMessage.Trim().Length == 0)
            {
                throw new BusinessException(T("Bitte gib eine Commit-Nachricht ein.", "Please enter a commit message."), "message");
            }
        }
    }

    /// <summary>
    /// The todo text for git. <paramref name="writeMessage"/> stores a message and returns its file; <paramref name="gitPath"/> is the git of the
    /// exec lines.
    /// </summary>
    public static string BuildTodo(IReadOnlyList<RebaseStep> steps, Func<string, string> writeMessage, string gitPath)
    {
        var todo = new StringBuilder();
        string? pendingMessage = null;
        var inGroup = false;
        var groupStart = 0;
        var git = ShellQuote(gitPath);

        void CloseGroup()
        {
            if (inGroup && pendingMessage is not null)
            {
                // the amend runs only when the group committed something: skipped (rebase --skip) or dropped as empty, HEAD is still the commit
                // before the group, and amending would give that commit the new message
                var file = writeMessage(pendingMessage);
                var head = ShellQuote(file + ".head");
                todo.Insert(groupStart, $"exec {git} rev-parse HEAD > {head}\n");
                todo.Append($"exec read before < {head}; test \"$({git} rev-parse HEAD)\" = \"$before\" || {git} commit --amend --only --allow-empty -F {ShellQuote(file)}\n");
            }

            pendingMessage = null;
            inGroup = false;
        }

        foreach (var step in steps)
        {
            var subject = step.Subject.ReplaceLineEndings(" ");
            switch (step.Action)
            {
                case RebaseAction.Drop:
                    todo.Append($"drop {step.Sha} {subject}\n");
                    continue;
                case RebaseAction.Squash or RebaseAction.Fixup:
                    todo.Append($"{(step.Action == RebaseAction.Squash ? "squash" : "fixup")} {step.Sha} {subject}\n");
                    if (step.Action == RebaseAction.Squash && !string.IsNullOrWhiteSpace(step.NewMessage))
                    {
                        pendingMessage = step.NewMessage;
                    }

                    continue;
            }

            CloseGroup();
            inGroup = true;
            groupStart = todo.Length;
            todo.Append($"{(step.Action == RebaseAction.Edit ? "edit" : "pick")} {step.Sha} {subject}\n");
            if (step.Action == RebaseAction.Reword && !string.IsNullOrWhiteSpace(step.NewMessage))
            {
                pendingMessage = step.NewMessage;
            }
        }

        CloseGroup();
        return todo.ToString();
    }

    /// <summary>A new folder for the plan and the messages of one rebase (old ones go).</summary>
    internal static string NewWorkFolder()
    {
        CleanUp();
        var folder = Path.Combine(WorkFolder, DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void CleanUp()
    {
        if (!Directory.Exists(WorkFolder))
        {
            return;
        }

        foreach (var folder in Directory.GetDirectories(WorkFolder))
        {
            if (Directory.GetCreationTimeUtc(folder) > DateTime.UtcNow.AddDays(-7))
            {
                continue;
            }

            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;
}
