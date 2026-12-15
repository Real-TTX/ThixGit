using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The accounts at hosters: the token only in SecretService (null keeps it, "" removes it, deleting forgets it), the addresses of each kind and
/// their APIs, the account of a host, the configuration lock.
/// </summary>
public sealed class AccountServiceTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        HttpClients.HandlerForTests = null;
        _data.Dispose();
    }

    [Fact]
    public void The_token_lives_in_the_secrets_kept_replaced_removed_and_forgotten_with_the_account()
    {
        var changes = new List<DataChange>();
        DataEvents.Changed += Record;
        try
        {
            var account = AccountService.Create(new AccountInput { Name = " GitHub ", Kind = HostingKind.GitHub, UserName = "anna", Token = " ghp_erster " });
            Assert.Equal(("GitHub", "https://github.com", "anna"), (account.Name, account.BaseUrl, account.UserName));
            Assert.True(AccountService.HasToken(account));
            Assert.Equal("ghp_erster", AccountService.Token(account));
            Assert.DoesNotContain("ghp_", ThixGitStore.ReadData(EntityKind.Account, account.Id));
            Assert.Contains(changes, change => change is { Kind: EntityKind.Account, IsRemote: false } && change.Id == account.Id);
            Assert.Null(AccountService.ToInput(account).Token); // the form never shows it

            AccountService.Update(account.Id, AccountService.ToInput(account) with { Name = "Privat" });
            Assert.Equal("ghp_erster", AccountService.Token(AccountService.Get(account.Id)!)); // null keeps
            AccountService.Update(account.Id, AccountService.ToInput(account) with { Token = "ghp_zweiter" });
            Assert.Equal("ghp_zweiter", AccountService.Token(account));
            AccountService.Update(account.Id, AccountService.ToInput(account) with { Token = "" });
            Assert.False(AccountService.HasToken(account)); // "" removes

            AccountService.Update(account.Id, AccountService.ToInput(account) with { Token = "ghp_dritter" });
            AccountService.Delete(account.Id);
            Assert.Null(AccountService.Get(account.Id));
            Assert.Null(SecretService.Read(account.SecretKey));
            Assert.Contains(ThixGitStore.Pending(10), row => row.Id == account.Id && row.IsDeleted);
            Assert.DoesNotContain("ghp_", File.ReadAllText(AppPaths.SettingsFile));
        }
        finally
        {
            DataEvents.Changed -= Record;
        }

        void Record(object? sender, DataChange change) => changes.Add(change);
    }

    [Fact]
    public void Each_kind_has_its_address_and_api_and_the_form_is_checked()
    {
        Assert.Equal(("https://github.com", "https://gitlab.com", "", ""),
            (AccountService.DefaultBaseUrl(HostingKind.GitHub), AccountService.DefaultBaseUrl(HostingKind.GitLab), AccountService.DefaultBaseUrl(HostingKind.Gitea),
                AccountService.DefaultBaseUrl(HostingKind.MatGit)));

        var github = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub });
        var enterprise = AccountService.Create(new AccountInput { Name = "Firma", Kind = HostingKind.GitHub, BaseUrl = "https://GHE.example.com/" });
        var gitlab = AccountService.Create(new AccountInput { Name = "GitLab", Kind = HostingKind.GitLab });
        var gitlabUnderPath = AccountService.Create(new AccountInput { Name = "Firma-GitLab", Kind = HostingKind.GitLab, BaseUrl = "https://example.com/gitlab/" });
        var gitea = AccountService.Create(new AccountInput { Name = "Gitea", Kind = HostingKind.Gitea, BaseUrl = "git.example.com:3000" });
        var matgit = AccountService.Create(new AccountInput { Name = "MatGit", Kind = HostingKind.MatGit, BaseUrl = "http://matgit.local" });
        Assert.Equal(("https://ghe.example.com", "https://gitlab.com", "https://example.com/gitlab", "https://git.example.com:3000", "http://matgit.local"),
            (enterprise.BaseUrl, gitlab.BaseUrl, gitlabUnderPath.BaseUrl, gitea.BaseUrl, matgit.BaseUrl));
        Assert.Equal("https://api.github.com", AccountService.ApiBaseUrl(github));
        Assert.Equal("https://ghe.example.com/api/v3", AccountService.ApiBaseUrl(enterprise));
        Assert.Equal("https://gitlab.com/api/v4", AccountService.ApiBaseUrl(gitlab));
        Assert.Equal("https://example.com/gitlab/api/v4", AccountService.ApiBaseUrl(gitlabUnderPath));
        Assert.Equal("https://git.example.com:3000/api/v1", AccountService.ApiBaseUrl(gitea));
        Assert.Equal("http://matgit.local/api/v1", AccountService.ApiBaseUrl(matgit));

        Assert.Equal("BaseUrl", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = "Gitea", Kind = HostingKind.Gitea })).Field);
        Assert.Equal("BaseUrl", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = "M", Kind = HostingKind.MatGit, BaseUrl = "ftp://x.example.com" })).Field);
        Assert.Equal("BaseUrl", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = "M", Kind = HostingKind.MatGit, BaseUrl = "https://anna:pw@x.example.com" })).Field);
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = " ", Kind = HostingKind.GitHub })).Field);
        Assert.Equal("Name", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = new string('x', 101), Kind = HostingKind.GitHub })).Field);
        Assert.Equal("Kind", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = "X", Kind = (HostingKind)9 })).Field);
        Assert.Equal("UserName", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = "X", UserName = "an na" })).Field);
        Assert.Equal("Token", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = "X", Token = "ghp_a b" })).Field);
        Assert.Throws<BusinessException>(() => AccountService.Update(Guid.NewGuid(), new AccountInput { Name = "X" }));
    }

    [Fact]
    public void The_account_of_a_host_prefers_the_one_with_a_token_and_the_matching_port()
    {
        var github = AccountService.Create(new AccountInput { Name = "A GitHub ohne Token", Kind = HostingKind.GitHub });
        var githubWithToken = AccountService.Create(new AccountInput { Name = "B GitHub", Kind = HostingKind.GitHub, Token = "ghp_x" });
        var gitea = AccountService.Create(new AccountInput { Name = "Gitea", Kind = HostingKind.Gitea, BaseUrl = "https://git.example.com:3000" });
        var otherGitea = AccountService.Create(new AccountInput { Name = "Gitea 2", Kind = HostingKind.Gitea, BaseUrl = "https://git.example.com:4000" });

        Assert.Equal(githubWithToken.Id, AccountService.ForHost("github.com")!.Id);
        Assert.Equal(githubWithToken.Id, AccountService.ForHost("GitHub.com")!.Id);
        Assert.Equal(githubWithToken.Id, AccountService.ForHost("ssh.github.com")!.Id);
        Assert.Equal(otherGitea.Id, AccountService.ForHost("git.example.com:4000")!.Id);
        Assert.Equal(gitea.Id, AccountService.ForHost("git.example.com:3000")!.Id);
        Assert.Contains(AccountService.ForHost("git.example.com:22")!.Id, new[] { gitea.Id, otherGitea.Id }); // ssh port: the host decides
        Assert.Null(AccountService.ForHost("gitlab.com"));
        Assert.Null(AccountService.ForHost(""));

        AccountService.Delete(githubWithToken.Id);
        Assert.Equal(github.Id, AccountService.ForHost("github.com")!.Id);
    }

    [Fact]
    public async Task The_test_says_who_the_token_belongs_to_or_why_not()
    {
        var hoster = new FakeHoster();
        HttpClients.HandlerForTests = hoster;
        var account = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, Token = "ghp_test" });
        hoster.Respond = _ => FakeHoster.Ok("""{"login":"anna","name":"Anna Berger"}""");
        Assert.Equal("Angemeldet als Anna Berger (anna)", await AccountService.TestAsync(account.Id));
        Assert.Equal(("https://api.github.com/user", "Bearer ghp_test"), (hoster.Requests[0].Uri.AbsoluteUri, hoster.Requests[0].Authorization));

        hoster.Respond = _ => FakeHoster.Json(System.Net.HttpStatusCode.Unauthorized, """{"message":"Bad credentials"}""");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => AccountService.TestAsync(account.Id));
        Assert.Equal(("Der Token wurde abgelehnt.", "Token"), (refused.Message, refused.Field));

        var gitea = AccountService.Create(new AccountInput { Name = "Gitea", Kind = HostingKind.Gitea, BaseUrl = "https://www.example.com", Token = "t" });
        hoster.Respond = _ => FakeHoster.Json(System.Net.HttpStatusCode.NotFound, "<html></html>");
        Assert.Equal("BaseUrl", (await Assert.ThrowsAsync<BusinessException>(() => AccountService.TestAsync(gitea.Id))).Field);

        AccountService.Update(account.Id, AccountService.ToInput(account) with { Token = "" });
        Assert.Equal("Token", (await Assert.ThrowsAsync<BusinessException>(() => AccountService.TestAsync(account.Id))).Field);
    }

    [Fact]
    public async Task The_token_stays_with_the_address_it_was_typed_for()
    {
        var hoster = new FakeHoster();
        HttpClients.HandlerForTests = hoster;
        var account = AccountService.Create(new AccountInput { Name = "Firma", Kind = HostingKind.Gitea, BaseUrl = "https://git.firma.de", UserName = "anna", Token = "firma-token" });
        Assert.Equal(("https", "git.firma.de", 443), AccountService.OriginOf(account));

        // the record changes elsewhere (it comes through the sync): another host, http, another port or another kind – the token is not used
        foreach (var changed in new[]
                 {
                     account with { BaseUrl = "https://git.privat.example" },
                     account with { BaseUrl = "http://git.firma.de" },
                     account with { BaseUrl = "https://git.firma.de:8443" },
                     account with { Kind = HostingKind.GitLab },
                 })
        {
            ThixGitStore.Save(changed);
            Assert.Null(AccountService.Token(changed));
            Assert.False(AccountService.HasToken(changed));
            Assert.True(AccountService.IsTokenForOtherAddress(changed));
            var origin = AccountService.OriginOf(changed)!.Value;
            Assert.Null(CredentialService.AnswerCredential(new CredentialRequest(origin.Scheme, origin.Host, origin.Port, null)));
        }

        var moved = await Assert.ThrowsAsync<BusinessException>(() => AccountService.TestAsync(account.Id));
        Assert.Equal(("Die Adresse des Kontos hat sich geändert – bitte gib den Token auf diesem Computer neu ein.", "Token"), (moved.Message, moved.Field));
        Assert.Empty(hoster.Requests); // the token never went to the new address
        await Assert.ThrowsAsync<BusinessException>(() => HostingService.RepositoriesAsync(account.Id, null));
        Assert.Empty(hoster.Requests);

        // back at its address: the token works again
        ThixGitStore.Save(account);
        Assert.Equal("firma-token", AccountService.Token(account));

        // changed here (in the form, the token kept): the token now belongs to the new address
        var updated = AccountService.Update(account.Id, AccountService.ToInput(account) with { BaseUrl = "https://git.firma.de:8443" });
        Assert.Equal("firma-token", AccountService.Token(updated));
        Assert.Equal(("anna", "firma-token"), CredentialService.AnswerCredential(new CredentialRequest("https", "git.firma.de", 8443, null)));
        Assert.Null(CredentialService.AnswerCredential(new CredentialRequest("https", "git.firma.de", null, null)));

        // a token kept before the binding (no address in it) is bound to the address the account has then
        SecretService.Save(updated.SecretKey, "alt-token");
        Assert.Equal("alt-token", AccountService.Token(updated));
        ThixGitStore.Save(updated with { BaseUrl = "https://anders.example" });
        Assert.Null(AccountService.Token(AccountService.Get(account.Id)!));
    }

    [Fact]
    public void The_policy_LockConfiguration_makes_the_accounts_read_only()
    {
        var account = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, Token = "ghp_x" });
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Contains("LockConfiguration", Assert.Throws<BusinessException>(() => AccountService.Create(new AccountInput { Name = "X" })).Message);
        Assert.Throws<BusinessException>(() => AccountService.Update(account.Id, AccountService.ToInput(account) with { Name = "Y" }));
        Assert.Throws<BusinessException>(() => AccountService.Delete(account.Id));
        Assert.Equal("GitHub", Assert.Single(AccountService.List()).Name);
        Assert.Equal("ghp_x", AccountService.Token(account));
    }
}
