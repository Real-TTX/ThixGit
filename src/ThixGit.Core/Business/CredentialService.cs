using System.Text.RegularExpressions;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>One question of git's credential protocol to the helper ("protocol=https", "host=git.firma.de:8443", "username=anna").</summary>
/// <param name="Protocol">"https" or "http" (lower case).</param>
/// <param name="Host">The host git connects to (lower case, without the port).</param>
/// <param name="Port">The port when git named one.</param>
/// <param name="UserName">The user name of the URL, if any.</param>
public sealed record CredentialRequest(string Protocol, string Host, int? Port, string? UserName);

/// <summary>What a git/ssh askpass prompt asks for.</summary>
public enum CredentialPromptKind { Username, Password, Passphrase, HostKey, Other }

/// <summary>A prompt taken apart: the kind, and for https prompts the URL's scheme, host, port and user name.</summary>
public sealed record ParsedCredentialPrompt(CredentialPromptKind Kind, string? Scheme, string? Host, int? Port, string? UserName)
{
    public bool IsSecret => Kind is CredentialPromptKind.Password or CredentialPromptKind.Passphrase;

    /// <summary>An http(s) user name or password – the prompts a hosting account can answer.</summary>
    public bool IsHttp => Scheme is "https" or "http";
}

/// <summary>
/// Answers git's and ssh's credential questions (docs/API.md §2, CLAUDE.md "Credentials"). The app starts it once (<see cref="Start"/>): it
/// opens the <see cref="AskpassPipe"/> and sets <see cref="GitCli.AskpassEnvironment"/>, so every git call gets
/// <list type="bullet">
/// <item>a credential helper: <c>credential.helper=!'&lt;ThixGit&gt;' --credential-helper</c> through GIT_CONFIG_COUNT/KEY/VALUE (git 2.31+;
/// after the person's own helpers). git hands it the request in its credential protocol – protocol, host (with port), user name, taken
/// from the URL by git itself – and the helper asks the app: a hosting account answers (<see cref="AnswerCredential"/>) when its address
/// has exactly this scheme, host and port (the scheme's default port when none is named) and its token is here and bound to that address;
/// the user name is the account's, else "x-access-token" (GitHub) / "oauth2" (GitLab), the password is the token;</item>
/// <item>GIT_ASKPASS = SSH_ASKPASS = ThixGit's own executable (SSH_ASKPASS_REQUIRE=force) for everything else – ssh passphrases, host keys,
/// ssh passwords and http(s) hosts no account answers: they go to the app's dialog (<see cref="PromptRequested"/>), never to an account.
/// The text of an askpass prompt is free text (an old git prints the URL's user name decoded, an ssh server may send any prompt), so it never
/// decides which token is sent. In the background (<see cref="BeginBackground"/>, the auto fetch) there is no dialog.</item>
/// </list>
/// Never logs an answer.
/// </summary>
public static partial class CredentialService
{
    private static readonly object Gate = new();
    private static readonly AsyncLocal<bool> Background = new();
    private static AskpassPipe? _pipe;

    /// <summary>Set by the app: shows the dialog for a prompt; null = cancelled.</summary>
    public static Func<CredentialPrompt, Task<string?>>? PromptRequested { get; set; }

    /// <summary>The pipe is open and git gets the askpass variables.</summary>
    public static bool IsStarted => _pipe is not null;

    /// <summary>
    /// Opens the pipe and gives git the askpass variables: <paramref name="executablePath"/> is ThixGit's executable (git runs it with the prompt
    /// as its only argument; Program recognises the call by THIXGIT_ASKPASS_PIPE). The app calls it at start-up; tests with their own path.
    /// </summary>
    public static void Start(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("The askpass program is missing.", nameof(executablePath));
        }

        lock (Gate)
        {
            StopLocked();
            var pipe = AskpassPipe.Start((prompt, interactive, cancellationToken) => AnswerAsync(prompt, interactive, cancellationToken),
                (request, _) => Task.FromResult(CredentialHelperAnswer(request)));
            _pipe = pipe;
            GitCli.AskpassEnvironment = () => AskpassVariables(executablePath, pipe.Name, Background.Value);
        }

        Log.Info("askpass: listening");
    }

    public static void Stop()
    {
        lock (Gate)
        {
            StopLocked();
        }
    }

    private static void StopLocked()
    {
        if (_pipe is null)
        {
            return;
        }

        GitCli.AskpassEnvironment = null;
        _pipe.Dispose();
        _pipe = null;
    }

    /// <summary>
    /// While the returned scope lives (this async flow, e.g. the auto fetch), git's prompts are answered from accounts only – never a dialog;
    /// Git Credential Manager is told not to ask either (GCM_INTERACTIVE=never).
    /// </summary>
    public static IDisposable BeginBackground()
    {
        var before = Background.Value;
        Background.Value = true;
        return new Scope(() => Background.Value = before);
    }

    /// <summary>This async flow runs in the background (the auto fetch): no dialog, and no git maintenance after a fetch.</summary>
    internal static bool IsBackground => Background.Value;

    /// <summary>
    /// The variables of one git call: askpass, the pipe, and ThixGit as the last credential helper (GIT_CONFIG_COUNT/KEY/VALUE, appended to
    /// configuration entries ThixGit's own environment may already pass on).
    /// </summary>
    internal static IReadOnlyDictionary<string, string> AskpassVariables(string executablePath, string pipeName, bool background, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var variables = new Dictionary<string, string>
        {
            ["GIT_ASKPASS"] = executablePath,
            ["SSH_ASKPASS"] = executablePath,
            ["SSH_ASKPASS_REQUIRE"] = "force",
            [AskpassPipe.PipeVariable] = pipeName,
            [AskpassPipe.ModeVariable] = background ? AskpassPipe.BackgroundMode : AskpassPipe.InteractiveMode,
        };
        if (background)
        {
            variables["GCM_INTERACTIVE"] = "never";
        }

        var index = int.TryParse(environment("GIT_CONFIG_COUNT"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var inherited)
            ? inherited
            : 0;
        variables["GIT_CONFIG_COUNT"] = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        variables[$"GIT_CONFIG_KEY_{index}"] = "credential.helper";
        variables[$"GIT_CONFIG_VALUE_{index}"] = CredentialHelperCommand(executablePath);
        return variables;
    }

    /// <summary>The helper as git's configuration names it: a shell command ("!'…/ThixGit.exe' --credential-helper"; git appends get/store/erase).</summary>
    internal static string CredentialHelperCommand(string executablePath) =>
        "!" + InteractiveRebase.ShellQuote(executablePath) + " " + AskpassPipe.CredentialHelperArgument;

    /// <summary>
    /// Answers a git/ssh askpass prompt ("Username for 'https://github.com': ", "Enter passphrase for key '…': ") with the UI
    /// (PromptRequested) – null = cancel. Accounts never answer a prompt (its text is not trustworthy): they answer git's credential helper
    /// questions (<see cref="AnswerCredential"/>), which git asks before it falls back to askpass.
    /// </summary>
    public static Task<string?> AnswerAsync(string prompt, CancellationToken cancellationToken = default) =>
        AnswerAsync(prompt, allowDialog: true, cancellationToken);

    /// <summary>As <see cref="AnswerAsync(string, CancellationToken)"/>; <paramref name="allowDialog"/> false = no answer (background).</summary>
    public static async Task<string?> AnswerAsync(string prompt, bool allowDialog, CancellationToken cancellationToken = default)
    {
        var parsed = Parse(prompt ?? "");
        cancellationToken.ThrowIfCancellationRequested();
        if (!allowDialog || PromptRequested is not { } ask)
        {
            Log.Info($"askpass: no answer for a {parsed.Kind} prompt{(parsed.Host is null ? "" : " for " + parsed.Host)}{(allowDialog ? "" : " (background)")}");
            return null;
        }

        return await ask(new CredentialPrompt((prompt ?? "").Trim(), parsed.Host, parsed.IsSecret, parsed.Kind == CredentialPromptKind.Passphrase));
    }

    // ---- git's credential helper -------------------------------------------------------------------------------------

    /// <summary>
    /// git's credential protocol ("key=value" lines: protocol, host, username, path, …) → the request; null when it is no http(s) request or
    /// the host is not a plain host name / IP address (with an optional port).
    /// </summary>
    public static CredentialRequest? ParseCredentialRequest(string text)
    {
        string? protocol = null, host = null, userName = null;
        foreach (var line in (text ?? "").Replace("\r", "").Split('\n'))
        {
            if (line.Length == 0)
            {
                break; // the end of the request
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var value = line[(equals + 1)..];
            switch (line[..equals])
            {
                case "protocol":
                    protocol = value.ToLowerInvariant();
                    break;
                case "host":
                    host = value;
                    break;
                case "username":
                    userName = value;
                    break;
            }
        }

        if (protocol is not ("https" or "http") || host is null)
        {
            return null;
        }

        var match = CredentialHost().Match(host);
        if (!match.Success)
        {
            return null;
        }

        int? port = null;
        if (match.Groups["port"].Success)
        {
            if (!int.TryParse(match.Groups["port"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                || number is < 1 or > 65535)
            {
                return null;
            }

            port = number;
        }

        return new CredentialRequest(protocol, match.Groups["host"].Value.ToLowerInvariant(), port, userName is { Length: > 0 } ? userName : null);
    }

    /// <summary>
    /// The account answering git's credential request: same scheme (an https request is never answered by an http account and the other way
    /// round), same host, same port (the scheme's default when none is named), its token here and bound to that address; with a user name
    /// the account of that name first. null = none – git then asks askpass (the dialog).
    /// </summary>
    public static (string UserName, string Password)? AnswerCredential(CredentialRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var account = FindAccount(request.Protocol, request.Host, request.Port, request.UserName);
        if (account is null)
        {
            Log.Info($"credential helper: no account for {request.Protocol}://{request.Host}{(request.Port is { } port ? ":" + port : "")}");
            return null;
        }

        Log.Info($"credential helper: {request.Protocol}://{request.Host} from the account \"{account.Value.Account.Name}\"");
        return (UserNameFor(account.Value.Account), account.Value.Token);
    }

    /// <summary>The helper's request as git wrote it → what the helper prints ("username=…\npassword=…\n"); null = nothing.</summary>
    internal static string? CredentialHelperAnswer(string requestText)
    {
        if (ParseCredentialRequest(requestText) is not { } request || AnswerCredential(request) is not { } answer)
        {
            return null;
        }

        // a value with a line break or another control character would add lines of its own to git's protocol
        if (answer.UserName.Length == 0 || answer.Password.Length == 0 || answer.UserName.Any(char.IsControl) || answer.Password.Any(char.IsControl))
        {
            Log.Warning("credential helper: the account's user name or token is not usable");
            return null;
        }

        return $"username={answer.UserName}\npassword={answer.Password}\n";
    }

    [GeneratedRegex(@"^(?<host>[A-Za-z0-9](?:[A-Za-z0-9.\-]*[A-Za-z0-9])?|\[[0-9A-Fa-f:.]+\])(?::(?<port>[0-9]{1,5}))?$")]
    private static partial Regex CredentialHost();

    // ---- prompts ---------------------------------------------------------------------------------------------------

    /// <summary>Takes a prompt of git (credential), ssh (passphrase, password, host key) or anything else apart.</summary>
    public static ParsedCredentialPrompt Parse(string prompt)
    {
        var text = (prompt ?? "").Trim();
        var http = HttpPrompt().Match(text);
        if (http.Success)
        {
            // only a plain URL counts (scheme, an optional user without '/', '?', '#', '@' or ':', host, port, a path without '@'): an old git
            // prints the user name decoded – "https://github.com/@evil.example" connects to evil.example –, so anything else has no host
            var kind = http.Groups["kind"].Value == "Username" ? CredentialPromptKind.Username : CredentialPromptKind.Password;
            var url = PlainUrl().Match(http.Groups["url"].Value);
            if (!url.Success || (url.Groups["port"].Success && !int.TryParse(url.Groups["port"].Value, out _)))
            {
                return new ParsedCredentialPrompt(kind, null, null, null, null);
            }

            var scheme = url.Groups["scheme"].Value.ToLowerInvariant();
            int? port = url.Groups["port"].Success ? int.Parse(url.Groups["port"].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
            if (port == (scheme == "https" ? 443 : 80))
            {
                port = null;
            }

            var user = url.Groups["user"].Success ? Uri.UnescapeDataString(url.Groups["user"].Value) : null;
            return new ParsedCredentialPrompt(kind, scheme, url.Groups["host"].Value.ToLowerInvariant(), port, user);
        }

        if (text.StartsWith("Enter passphrase", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedCredentialPrompt(CredentialPromptKind.Passphrase, null, null, null, null);
        }

        if (text.Contains("continue connecting", StringComparison.OrdinalIgnoreCase))
        {
            var host = HostKeyHost().Match(text);
            return new ParsedCredentialPrompt(CredentialPromptKind.HostKey, "ssh", host.Success ? host.Groups["host"].Value.ToLowerInvariant() : null, null, null);
        }

        var ssh = SshPasswordPrompt().Match(text);
        if (ssh.Success)
        {
            return new ParsedCredentialPrompt(CredentialPromptKind.Password, "ssh", ssh.Groups["host"].Value.ToLowerInvariant(), null, ssh.Groups["user"].Value);
        }

        var secret = SecretWords().IsMatch(text);
        return new ParsedCredentialPrompt(secret ? CredentialPromptKind.Password : CredentialPromptKind.Other, null, null, null, null);
    }

    [GeneratedRegex(@"^(?<kind>Username|Password) for '(?<url>[^']+)'\s*:?\s*$")]
    private static partial Regex HttpPrompt();

    [GeneratedRegex(@"^(?<scheme>[Hh][Tt][Tt][Pp][Ss]?)://(?:(?<user>[^/?#@:\s]+)@)?(?<host>[A-Za-z0-9](?:[A-Za-z0-9.\-]*[A-Za-z0-9])?|\[[0-9A-Fa-f:.]+\])(?::(?<port>[0-9]{1,5}))?(?<path>/[^\s@?#]*)?$")]
    private static partial Regex PlainUrl();

    [GeneratedRegex(@"authenticity of host '(?<host>[^' (]+)")]
    private static partial Regex HostKeyHost();

    [GeneratedRegex(@"^(?<user>[^@\s']+)@(?<host>[^'\s]+)'s password:")]
    private static partial Regex SshPasswordPrompt();

    [GeneratedRegex(@"password|passphrase|\bPIN\b|token", RegexOptions.IgnoreCase)]
    private static partial Regex SecretWords();

    // ---- accounts --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The account for exactly this scheme, host and port (null = the scheme's default) with a token on this computer that is bound to that
    /// address (<see cref="AccountService.Token"/>); with a user name in the URL the account answering that name first.
    /// </summary>
    internal static (HostingAccount Account, string Token)? FindAccount(string scheme, string host, int? port, string? userName)
    {
        var candidates = new List<(HostingAccount Account, string Token)>();
        foreach (var account in ThixGitStore.Load<HostingAccount>())
        {
            if (!OriginMatches(account, scheme, host, port))
            {
                continue;
            }

            var token = AccountService.Token(account);
            if (!string.IsNullOrEmpty(token))
            {
                candidates.Add((account, token));
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        if (userName is { Length: > 0 })
        {
            foreach (var candidate in candidates)
            {
                if (string.Equals(UserNameFor(candidate.Account), userName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }

        return candidates.OrderBy(candidate => candidate.Account.Name, StringComparer.CurrentCultureIgnoreCase).First();
    }

    /// <summary>The user name git sends with the token: the account's, else what the hoster takes for tokens.</summary>
    public static string UserNameFor(HostingAccount account) =>
        !string.IsNullOrWhiteSpace(account.UserName)
            ? account.UserName.Trim()
            : account.Kind switch
            {
                HostingKind.GitHub => "x-access-token",
                HostingKind.GitLab => "oauth2",
                _ => "git",
            };

    /// <summary>Different schemes or ports are different servers: no wildcard on either side, a missing port is the scheme's default.</summary>
    private static bool OriginMatches(HostingAccount account, string scheme, string host, int? port)
    {
        if (AccountService.OriginOf(account) is not { } origin)
        {
            return false;
        }

        var effectivePort = port ?? (scheme == "https" ? 443 : scheme == "http" ? 80 : -1);
        return origin.Scheme == scheme && string.Equals(origin.Host, host, StringComparison.OrdinalIgnoreCase) && origin.Port == effectivePort;
    }

    private sealed class Scope(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}
