using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Turns git's error output (English: every call runs with LC_ALL=C) into a <see cref="GitException"/> with a German message for the person
/// and git's own text as Details.
/// </summary>
public static class GitErrors
{
    private static readonly (GitFailure Failure, string Message, string English, string[] Patterns)[] Rules =
    [
        (GitFailure.UnsafeRepository, "Git vertraut diesem Ordner nicht, weil er einem anderen Benutzer gehört. Füge ihn mit „git config --global --add safe.directory <Ordner>“ hinzu.", "Git does not trust this folder because it belongs to another user. Add it with “git config --global --add safe.directory <folder>”.",
            ["detected dubious ownership", "unsafe repository"]),
        (GitFailure.NotARepository, "Das ist kein Git-Repository.", "This is not a Git repository.", ["not a git repository"]),
        (GitFailure.Authentication, "Die Anmeldung beim Server ist fehlgeschlagen. Prüfe Benutzername, Token oder SSH-Schlüssel.", "Signing in to the server failed. Check the user name, token or SSH key.",
            ["authentication failed", "could not read username", "could not read password", "permission denied (publickey", "invalid username or password",
             "terminal prompts disabled", "http basic: access denied", "returned error: 401", "returned error: 403", "host key verification failed",
             "invalid credentials", "bad credentials"]),
        (GitFailure.Network, "Der Server ist nicht erreichbar. Prüfe die Netzwerkverbindung und die Adresse.", "The server cannot be reached. Check the network connection and the address.",
            ["could not resolve host", "could not resolve hostname", "timed out", "connection refused", "network is unreachable", "failed to connect",
             "could not connect", "connection reset", "unable to access", "no route to host", "ssl certificate problem", "the remote end hung up unexpectedly"]),
        (GitFailure.Rejected, "Der Push mit Force wurde abgelehnt: Der Branch hat sich auf dem Server inzwischen geändert. Hole zuerst die neuen Commits.", "The force push was rejected: the branch has changed on the server in the meantime. Get the new commits first.",
            ["stale info"]),
        (GitFailure.Rejected, "Der Push mit Force wurde abgelehnt: Auf dem Server gibt es Commits, die hier abgerufen, aber noch nicht übernommen wurden (z. B. vom Abruf im Hintergrund). Führe sie zuerst zusammen oder rebase auf sie.", "The force push was rejected: the server has commits that were fetched here but not integrated yet (e.g. by the background fetch). Merge them first or rebase onto them.",
            ["remote ref updated since checkout"]),
        (GitFailure.Rejected, "Der Push wurde abgelehnt: Auf dem Server gibt es Commits, die hier fehlen. Hole sie zuerst (Pull).", "The push was rejected: the server has commits that are missing here. Get them first (pull).",
            ["non-fast-forward", "[rejected]", "updates were rejected", "fetch first"]),
        (GitFailure.Rejected, "Der Server hat den Push abgelehnt.", "The server rejected the push.", ["[remote rejected]", "hook declined", "protected branch"]),
        (GitFailure.LocalChangesWouldBeOverwritten, "Deine lokalen Änderungen würden überschrieben. Committe oder stashe sie zuerst.", "Your local changes would be overwritten. Commit or stash them first.",
            ["local changes to the following files would be overwritten", "would be overwritten by", "not uptodate. cannot merge"]),
        (GitFailure.UncommittedChanges, "Es gibt nicht committete Änderungen. Committe oder stashe sie zuerst.", "There are uncommitted changes. Commit or stash them first.",
            ["you have unstaged changes", "your index contains uncommitted changes", "please commit or stash them"]),
        (GitFailure.NothingToCommit, "Es gibt nichts zu committen.", "There is nothing to commit.", ["nothing to commit", "no changes added to commit", "nothing added to commit"]),
        (GitFailure.NotFullyMerged, "Der Branch ist nicht vollständig zusammengeführt: Seine Commits gingen verloren.", "The branch is not fully merged: its commits would be lost.", ["is not fully merged"]),
        (GitFailure.Locked, "Ein anderer Git-Vorgang läuft gerade in diesem Repository (index.lock). Warte kurz oder lösche die Sperrdatei, wenn kein Git mehr läuft.", "Another Git operation is running in this repository (index.lock). Wait a moment, or delete the lock file if no Git is running any more.",
            [".lock': file exists", "index.lock", "unable to create '"]),
        (GitFailure.MissingIdentity, "Git kennt deinen Namen und deine E-Mail-Adresse nicht. Wähle ein Profil für das Repository.", "Git does not know your name and email address. Choose a profile for the repository.",
            ["please tell me who you are", "empty ident name", "unable to auto-detect email address"]),
        (GitFailure.SigningFailed, "Das Signieren ist fehlgeschlagen. Prüfe den Signierschlüssel des Profils.", "Signing failed. Check the profile's signing key.", ["gpg failed to sign", "failed to sign", "error: gpg"]),
        (GitFailure.NoCommits, "Das Repository hat noch keine Commits.", "The repository has no commits yet.", ["does not have any commits yet", "your current branch appears to be broken"]),
        (GitFailure.AlreadyExists, "Das gibt es schon.", "That already exists.", ["already exists"]),
        (GitFailure.NotFound, "Das Repository wurde auf dem Server nicht gefunden – oder du hast keinen Zugriff darauf.", "The repository was not found on the server – or you have no access to it.",
            ["repository not found", "does not appear to be a git repository"]),
        (GitFailure.NotFound, "Diesen Commit, Branch oder Pfad gibt es nicht.", "This commit, branch or path does not exist.",
            ["unknown revision", "bad revision", "invalid reference", "not a valid object name", "did not match any", "not a commit", "no such ref",
             "couldn't find remote ref", "not a valid ref", "bad object", "does not exist"]),
        (GitFailure.Conflict, "Es gibt Konflikte. Löse sie und mache dann weiter.", "There are conflicts. Resolve them, then continue.", ["conflict", "unmerged files", "needs merge", "you have not concluded"]),
    ];

    public static GitException ToException(GitResult result) => ToException(result.ExitCode, result.Error, result.Output);

    public static GitException ToException(int exitCode, string error, string output)
    {
        var text = error.Trim().Length > 0 ? error : output;
        var lower = text.ToLowerInvariant();
        foreach (var (failure, message, english, patterns) in Rules)
        {
            if (patterns.Any(pattern => lower.Contains(pattern, StringComparison.Ordinal)))
            {
                return new GitException(T(message, english), GitCli.StripCredentials(text.Trim()), exitCode)
                {
                    Failure = failure,
                    IsAuthenticationFailure = failure == GitFailure.Authentication,
                    IsNetworkFailure = failure == GitFailure.Network,
                    IsRejected = failure == GitFailure.Rejected,
                };
            }
        }

        return new GitException(F("Git ist mit einem Fehler beendet (Code {0}): {1}", "Git ended with an error (code {0}): {1}", exitCode, FirstLine(text)), GitCli.StripCredentials(text.Trim()), exitCode);
    }

    /// <summary>The first meaningful line of git's message without "fatal: " / "error: ".</summary>
    internal static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(entry => !entry.StartsWith("hint:", StringComparison.Ordinal)) ?? "";
        foreach (var prefix in new[] { "fatal: ", "error: ", "warning: " })
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                line = line[prefix.Length..];
            }
        }

        return GitCli.StripCredentials(line.Length > 0 ? line : T("keine Meldung", "no message"));
    }
}
