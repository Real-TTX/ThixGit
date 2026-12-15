using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The Git identities: exactly one default while there are profiles (the first one, a new choice moves it, unticking or deleting it moves it to
/// the first other one by name), the checks of the form (e-mail, signing key – never a private one), the prefill from git config --global and the
/// configuration lock.
/// </summary>
public sealed class ProfileServiceTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    private static ProfileInput Input(string name, bool isDefault = false) =>
        new() { DisplayName = name, UserName = "Anna Berger", Email = $"{name.ToLowerInvariant()}@example.com", IsDefault = isDefault };

    private static IReadOnlyList<string> Defaults() => ProfileService.List().Where(profile => profile.IsDefault).Select(profile => profile.DisplayName).ToList();

    [Fact]
    public void There_is_always_exactly_one_default_while_there_are_profiles()
    {
        Assert.Null(ProfileService.Default());
        var work = ProfileService.Create(Input("Arbeit"));
        Assert.True(work.IsDefault); // the first one
        var home = ProfileService.Create(Input("Privat"));
        Assert.Equal(["Arbeit"], Defaults());

        var club = ProfileService.Create(Input("Verein", isDefault: true));
        Assert.Equal(["Verein"], Defaults());
        Assert.Equal(club.Id, ProfileService.Default()!.Id);

        ProfileService.Update(home.Id, ProfileService.ToInput(home) with { IsDefault = true });
        Assert.Equal(["Privat"], Defaults());

        // unticking the default: the first other one by name takes over
        ProfileService.Update(home.Id, ProfileService.ToInput(ProfileService.Get(home.Id)!) with { IsDefault = false });
        Assert.Equal(["Arbeit"], Defaults());

        // deleting the default: the first remaining one by name
        ProfileService.Delete(work.Id);
        Assert.Equal(["Privat"], Defaults());
        ProfileService.Delete(home.Id);
        Assert.Equal(["Verein"], Defaults());

        // the only profile stays the default even when unticked
        ProfileService.Update(club.Id, ProfileService.ToInput(ProfileService.Get(club.Id)!) with { IsDefault = false });
        Assert.Equal(["Verein"], Defaults());
        ProfileService.Delete(club.Id);
        Assert.Null(ProfileService.Default());
        Assert.Empty(ProfileService.List());
    }

    [Fact]
    public void Deleting_a_profile_points_its_repositories_to_the_default()
    {
        var work = ProfileService.Create(Input("Arbeit"));
        var repository = new RepositoryRecord { Name = "ThixGit", ProfileId = work.Id };
        ThixGitStore.Save(repository);
        ProfileService.Delete(work.Id);
        Assert.Null(ThixGitStore.Find<RepositoryRecord>(repository.Id)!.ProfileId);
        Assert.Contains(ThixGitStore.Pending(10), row => row.Id == repository.Id && !row.IsDeleted);
    }

    [Fact]
    public void The_form_is_checked_and_a_private_key_is_refused()
    {
        string? FieldOf(ProfileInput input) => Assert.Throws<BusinessException>(() => ProfileService.Create(input)).Field;

        Assert.Equal("DisplayName", FieldOf(Input("Arbeit") with { DisplayName = " " }));
        Assert.Equal("DisplayName", FieldOf(Input("Arbeit") with { DisplayName = new string('x', 101) }));
        Assert.Equal("UserName", FieldOf(Input("Arbeit") with { UserName = "" }));
        Assert.Equal("UserName", FieldOf(Input("Arbeit") with { UserName = "Anna <anna@example.com>" }));
        Assert.Equal("Email", FieldOf(Input("Arbeit") with { Email = "" }));
        foreach (var email in new[] { "anna", "anna@", "@example.com", "an na@example.com", "anna@@example.com", "anna@.com" })
        {
            Assert.Equal("Email", FieldOf(Input("Arbeit") with { Email = email }));
        }

        Assert.Equal("SigningFormat", FieldOf(Input("Arbeit") with { SigningFormat = (SigningFormat)5 }));
        Assert.Equal("SigningKey", FieldOf(Input("Arbeit") with { SigningFormat = SigningFormat.Ssh, SigningKey = " " }));
        Assert.Equal("SigningKey", FieldOf(Input("Arbeit") with
        {
            SigningFormat = SigningFormat.Ssh,
            SigningKey = "-----BEGIN OPENSSH PRIVATE KEY----- b3BlbnNzaC1rZXktdjE=",
        }));
        Assert.Empty(ProfileService.List());

        var profile = ProfileService.Create(Input("Arbeit") with { Email = " anna@firma.example ", SigningFormat = SigningFormat.None, SigningKey = "ABCDEF" });
        Assert.Equal(("anna@firma.example", "", SigningFormat.None), (profile.Email, profile.SigningKey, profile.SigningFormat)); // no format: no key
        var signed = ProfileService.Update(profile.Id, ProfileService.ToInput(profile) with { SigningFormat = SigningFormat.OpenPgp, SigningKey = "3AA5C34371567BD2" });
        Assert.Equal(("3AA5C34371567BD2", SigningFormat.OpenPgp), (signed.SigningKey, signed.SigningFormat));
        Assert.Equal("anna@localhost", ProfileService.Create(Input("Lokal") with { Email = "anna@localhost" }).Email);
        Assert.Throws<BusinessException>(() => ProfileService.Update(Guid.NewGuid(), Input("X")));
    }

    [Fact]
    public void The_policy_LockConfiguration_makes_the_profiles_read_only()
    {
        var profile = ProfileService.Create(Input("Arbeit"));
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.Throws<BusinessException>(() => ProfileService.Create(Input("Privat")));
        Assert.Throws<BusinessException>(() => ProfileService.Update(profile.Id, Input("Privat")));
        Assert.Throws<BusinessException>(() => ProfileService.Delete(profile.Id));
        Assert.Equal("Arbeit", Assert.Single(ProfileService.List()).DisplayName);
    }

    [Fact]
    public async Task The_form_can_start_from_git_config_global()
    {
        using var repo = new TestRepo(init: false);
        var input = await ProfileService.FromGlobalConfigAsync();
        Assert.Equal((TestRepo.AuthorName, TestRepo.AuthorName, TestRepo.AuthorEmail, SigningFormat.None, "", true),
            (input.DisplayName, input.UserName, input.Email, input.SigningFormat, input.SigningKey, input.IsDefault));

        File.AppendAllText(repo.GlobalConfig, "\n[user]\n\tsigningkey = ~/.ssh/id_ed25519.pub\n[gpg]\n\tformat = ssh\n");
        input = await ProfileService.FromGlobalConfigAsync();
        Assert.Equal((SigningFormat.Ssh, "~/.ssh/id_ed25519.pub"), (input.SigningFormat, input.SigningKey));
        var profile = ProfileService.Create(input);
        Assert.True(profile.IsDefault);
        Assert.False((await ProfileService.FromGlobalConfigAsync()).IsDefault);

        File.WriteAllText(repo.GlobalConfig, "[user]\n\tsigningkey = 3AA5C34371567BD2\n");
        input = await ProfileService.FromGlobalConfigAsync();
        Assert.Equal(("Standard", "", SigningFormat.OpenPgp), (input.DisplayName, input.UserName, input.SigningFormat)); // gpg.format missing: openpgp
    }
}
