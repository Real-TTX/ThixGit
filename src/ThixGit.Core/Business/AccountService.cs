using ThixGit.Core.Infrastructure;
using ThixGit.Core.Infrastructure.Hosting;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The accounts at hosters (synced with MatCloud – without the token). The token lives only in <see cref="SecretService"/> under
/// <see cref="HostingAccount.SecretKeyOf"/> on the computer it was typed on; it is never in a record, a sync item or the log. Writes check
/// <see cref="AccessPolicy.EnsureConfigurationEditable"/>, <see cref="TestAsync"/> checks <see cref="AccessPolicy.EnsureNetworkAllowed"/>.
/// <para>
/// The token is bound to the address it was typed for: the kind, scheme, host and port (<see cref="OriginOf"/>) are kept with it inside the
/// protected value. When the record's address or kind changes on another computer (it arrives through the sync) the token here is no longer
/// used – <see cref="Token"/> is null ("Adresse geändert – Token bitte neu eingeben") – so whoever controls a synced record never decides
/// where this computer's token goes. Changing the address here keeps the token (the person does it on this computer).
/// </para>
/// </summary>
public static class AccountService
{
    public const int MaxNameLength = 100;
    public const int MaxTokenLength = 4000;

    public static IReadOnlyList<HostingAccount> List() => ThixGitStore.Load<HostingAccount>();

    public static HostingAccount? Get(Guid id) => ThixGitStore.Find<HostingAccount>(id);

    /// <summary>A token for the account's current address is on this computer – or one in a closed keyring (Linux): a list asks nobody for a password.</summary>
    public static bool HasToken(HostingAccount a) => IsTokenLocked(a) || Token(a) is not null;

    /// <summary>Linux: the token is here, but its keyring is closed.</summary>
    internal static bool IsTokenLocked(HostingAccount a) => SecretService.Has(a.SecretKey) && TokenStore.IsLocked(a.SecretKey);

    internal static string KeyringLocked => T("Schlüsselbund gesperrt – zum Entsperren die App neu starten", "Keyring locked – restart the app to unlock it");

    /// <summary>
    /// The token on this computer for the account's current address (null: none here – "Token fehlt auf diesem Computer" – or it was typed
    /// for another address, <see cref="IsTokenForOtherAddress"/>). Never log it.
    /// </summary>
    public static string? Token(HostingAccount a)
    {
        if (SecretService.Read(a.SecretKey) is not { Length: > 0 } stored || BindingOf(a) is not { } binding)
        {
            return null;
        }

        var newline = stored.IndexOf('\n');
        if (newline < 0)
        {
            // kept before tokens were bound to their address: bound to the address the account has now
            SecretService.Save(a.SecretKey, binding + "\n" + stored);
            return stored;
        }

        if (stored[..newline] == binding)
        {
            return stored[(newline + 1)..];
        }

        Log.Info($"Account {a.Id}: the token here belongs to another address – not used");
        return null;
    }

    /// <summary>A token is here but was typed for another address or kind of the account (changed on another computer): type it again.</summary>
    public static bool IsTokenForOtherAddress(HostingAccount a) => SecretService.Has(a.SecretKey) && !IsTokenLocked(a) && Token(a) is null;

    /// <summary>
    /// Scheme, host and port (the scheme's default when none is given) of the account's address – github.com / gitlab.com when it is empty,
    /// api.github.com counts as github.com; null when the address is no http(s) address.
    /// </summary>
    public static (string Scheme, string Host, int Port)? OriginOf(HostingAccount a)
    {
        var address = a.BaseUrl?.Trim() ?? "";
        if (address.Length == 0)
        {
            address = DefaultBaseUrl(a.Kind);
        }

        if (address.Length == 0)
        {
            return null;
        }

        if (!address.Contains("://", StringComparison.Ordinal))
        {
            address = "https://" + address;
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || uri.Host.Length == 0)
        {
            return null;
        }

        var host = uri.Host.ToLowerInvariant();
        if (a.Kind == HostingKind.GitHub && host == "api.github.com")
        {
            host = "github.com";
        }

        return (uri.Scheme, host, uri.Port);
    }

    /// <summary>What a token is bound to: "GitHub|https://github.com:443".</summary>
    private static string? BindingOf(HostingAccount a) => OriginOf(a) is { } origin ? $"{a.Kind}|{origin.Scheme}://{origin.Host}:{origin.Port}" : null;

    public static AccountInput ToInput(HostingAccount a) => new()
    {
        Name = a.Name,
        Kind = a.Kind,
        BaseUrl = a.BaseUrl,
        UserName = a.UserName,
        Token = null,
    };

    /// <summary>The address a kind has without asking: https://github.com, https://gitlab.com; "" for Gitea and MatGit (they need one).</summary>
    public static string DefaultBaseUrl(HostingKind kind) => kind switch
    {
        HostingKind.GitHub => "https://github.com",
        HostingKind.GitLab => "https://gitlab.com",
        _ => "",
    };

    /// <summary>The API address of the account (GitHub: api.github.com or &lt;base&gt;/api/v3; GitLab /api/v4; Gitea/MatGit /api/v1).</summary>
    public static string ApiBaseUrl(HostingAccount a) => HostingClients.ApiBaseUrl(a);

    /// <summary>
    /// The account whose address has this host (github.com for GitHub without an address). Several: the one with a token on this computer, then
    /// the first by name. A port in <paramref name="host"/> ("git.example.com:3000") must match when the account names one.
    /// </summary>
    public static HostingAccount? ForHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var (hostName, port) = SplitHost(host.Trim().ToLowerInvariant());
        if (hostName == "ssh.github.com")
        {
            hostName = "github.com";
        }

        var candidates = List()
            .Select(account => (Account: account, Uri: BaseUri(account)))
            .Where(entry => entry.Uri is not null && entry.Uri.Host.Equals(hostName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (port is not null && candidates.Any(entry => !entry.Uri!.IsDefaultPort && entry.Uri.Port == port))
        {
            candidates = candidates.Where(entry => !entry.Uri!.IsDefaultPort && entry.Uri.Port == port).ToList();
        }

        return candidates.Select(entry => entry.Account).OrderByDescending(HasToken).FirstOrDefault();
    }

    public static HostingAccount Create(AccountInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var valid = Validate(input);
        var account = DataWrites.Save(Apply(new HostingAccount(), valid));
        StoreToken(account, valid.Token);
        Log.Info($"Account {account.Id} ({account.Kind}) created");
        return account;
    }

    /// <summary>Changes the account; <see cref="AccountInput.Token"/> null keeps the token, "" removes it.</summary>
    public static HostingAccount Update(Guid id, AccountInput input)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = Get(id) ?? throw NotFound();
        var valid = Validate(input);
        var kept = valid.Token is null ? Token(current) : null;
        var account = DataWrites.Save(Apply(current, valid));
        if (kept is not null && BindingOf(account) != BindingOf(current))
        {
            // the address changed here, the token is kept: it now belongs to the new address
            StoreToken(account, kept);
            return account;
        }

        StoreToken(account, valid.Token);
        return account;
    }

    /// <summary>Deletes the account (on every computer of the account) and forgets its token here.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (Get(id) is { } account)
        {
            DataWrites.Delete(account);
            Log.Info($"Account {id} deleted");
        }

        SecretService.Forget(HostingAccount.SecretKeyOf(id));
    }

    /// <summary>Asks the hoster who the token belongs to: "Angemeldet als …" or a BusinessException (token refused, address wrong, offline).</summary>
    public static async Task<string> TestAsync(Guid id, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        var account = Get(id) ?? throw NotFound();
        var token = await Task.Run(() => Token(account), cancellationToken) ?? throw new BusinessException(IsTokenLocked(account) ? KeyringLocked
            : IsTokenForOtherAddress(account)
            ? T("Die Adresse des Kontos hat sich geändert – bitte gib den Token auf diesem Computer neu ein.", "The account's address has changed – please enter the token on this computer again.")
            : T("Auf diesem Computer ist für dieses Konto kein Token gespeichert.", "No token is saved on this computer for this account."), nameof(AccountInput.Token));
        HostingUser user;
        try
        {
            user = await HostingClients.Create(account, token).CurrentUserAsync(cancellationToken);
        }
        catch (HostingException exception)
        {
            throw new BusinessException(exception.Message, exception.IsUnauthorized ? nameof(AccountInput.Token) : exception.IsNotFound ? nameof(AccountInput.BaseUrl) : null);
        }

        if (user.Login.Length == 0)
        {
            throw new BusinessException(T("Der Hoster hat keinen Benutzer genannt (ist die Adresse richtig?).", "The hoster named no user (is the address right?)."), nameof(AccountInput.BaseUrl));
        }

        return user.Name.Length > 0 && user.Name != user.Login ? F("Angemeldet als {0} ({1})", "Signed in as {0} ({1})", user.Name, user.Login) : F("Angemeldet als {0}", "Signed in as {0}", user.Login);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>The address as it is kept: http(s) ("https://" when missing), lower-case host, no trailing slash, no query, no user.</summary>
    public static string NormalizeBaseUrl(string baseUrl, HostingKind kind)
    {
        var text = (baseUrl ?? "").Trim();
        if (text.Length == 0)
        {
            var fallback = DefaultBaseUrl(kind);
            return fallback.Length > 0
                ? fallback
                : throw new BusinessException(T("Bitte gib die Adresse des Servers ein (z. B. https://git.example.com).", "Please enter the server's address (e.g. https://git.example.com)."), nameof(AccountInput.BaseUrl));
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || uri.Host.Length == 0)
        {
            throw new BusinessException(T("Das ist keine gültige Adresse (z. B. https://git.example.com).", "This is not a valid address (e.g. https://git.example.com)."), nameof(AccountInput.BaseUrl));
        }

        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new BusinessException(T("Bitte nur die Adresse des Servers angeben – ohne Benutzer, Passwort oder Parameter.", "Please enter only the server's address – without user, password or parameters."), nameof(AccountInput.BaseUrl));
        }

        var port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        return $"{uri.Scheme}://{uri.Host.ToLowerInvariant()}{port}{uri.AbsolutePath.TrimEnd('/')}";
    }

    private static AccountInput Validate(AccountInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(input.Kind))
        {
            throw new BusinessException(T("Diese Art von Konto gibt es nicht.", "This kind of account does not exist."), nameof(AccountInput.Kind));
        }

        var name = input.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte gib einen Namen für das Konto ein.", "Please enter a name for the account."), nameof(AccountInput.Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException(F("Der Name ist zu lang (höchstens {0} Zeichen).", "The name is too long (at most {0} characters).", MaxNameLength), nameof(AccountInput.Name));
        }

        var userName = input.UserName.Trim();
        if (userName.Length > MaxNameLength || userName.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            throw new BusinessException(T("Der Benutzername darf keine Leerzeichen enthalten.", "The user name must not contain spaces."), nameof(AccountInput.UserName));
        }

        var token = input.Token?.Trim();
        if (token is { Length: > 0 } && (token.Length > MaxTokenLength || token.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))))
        {
            throw new BusinessException(T("Der Token darf keine Leerzeichen oder Zeilenumbrüche enthalten.", "The token must not contain spaces or line breaks."), nameof(AccountInput.Token));
        }

        return input with { Name = name, UserName = userName, BaseUrl = NormalizeBaseUrl(input.BaseUrl, input.Kind), Token = token };
    }

    private static HostingAccount Apply(HostingAccount account, AccountInput input) => account with
    {
        Name = input.Name,
        Kind = input.Kind,
        BaseUrl = input.BaseUrl,
        UserName = input.UserName,
    };

    /// <summary>null: keep; "": forget; else: save (protected, this computer only), bound to the account's address.</summary>
    private static void StoreToken(HostingAccount account, string? token)
    {
        if (token is null)
        {
            return;
        }

        if (token.Length == 0 || BindingOf(account) is not { } binding)
        {
            SecretService.Forget(account.SecretKey);
            return;
        }

        SecretService.Save(account.SecretKey, binding + "\n" + token);
    }

    private static Uri? BaseUri(HostingAccount account)
    {
        var baseUrl = account.BaseUrl.Length > 0 ? account.BaseUrl : DefaultBaseUrl(account.Kind);
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ? uri : null;
    }

    private static (string Host, int? Port) SplitHost(string host)
    {
        var colon = host.LastIndexOf(':');
        if (colon > 0 && !host.Contains(']') && int.TryParse(host[(colon + 1)..], out var port))
        {
            return (host[..colon], port);
        }

        return (host, null);
    }

    private static BusinessException NotFound() => new(T("Das Konto gibt es nicht mehr.", "The account no longer exists."));
}
