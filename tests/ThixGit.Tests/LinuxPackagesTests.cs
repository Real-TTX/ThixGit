using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>Linux without git: the package manager of the system installs it, asked through pkexec.</summary>
public sealed class LinuxPackagesTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly List<string> _calls = [];

    public void Dispose()
    {
        LinuxPackages.ReleaseForTests = null;
        _data.Dispose();
    }

    [Theory]
    [InlineData("PRETTY_NAME=\"Debian GNU/Linux 13 (trixie)\"\nNAME=\"Debian GNU/Linux\"\nVERSION_ID=\"13\"\nID=debian\n", "apt-get install -y git")]
    [InlineData("NAME=\"Ubuntu\"\nID=ubuntu\nID_LIKE=debian\nVARIANT_ID=x\n", "apt-get install -y git")]
    [InlineData("NAME=\"Linux Mint\"\nID=linuxmint\nID_LIKE=\"ubuntu debian\"\n", "apt-get install -y git")]
    [InlineData("NAME=\"Fedora Linux\"\nID=fedora\n", "dnf install -y git")]
    [InlineData("NAME=\"Rocky Linux\"\nID=\"rocky\"\nID_LIKE=\"rhel centos fedora\"\n", "dnf install -y git")]
    [InlineData("NAME=\"openSUSE Tumbleweed\"\nID=\"opensuse-tumbleweed\"\nID_LIKE=\"opensuse suse\"\n", "zypper --non-interactive install git")]
    [InlineData("NAME=\"openSUSE Leap\"\nID=\"opensuse-leap\"\nID_LIKE=\"suse opensuse\"\n", "zypper --non-interactive install git")]
    [InlineData("NAME=\"Arch Linux\"\r\nID=arch\r\n", "pacman -S --noconfirm --needed git")]
    [InlineData("NAME='EndeavourOS'\nID='endeavouros'\nID_LIKE='arch'\n", "pacman -S --noconfirm --needed git")]
    [InlineData("NAME=NixOS\nID=nixos\n", null)]
    [InlineData("", null)]
    public void The_command_fits_the_system(string release, string? command)
    {
        LinuxPackages.ReleaseForTests = release;

        Assert.Equal(command, GitService.LinuxInstallCommand);
    }

    [Fact]
    public async Task Git_is_installed_with_the_rights_the_system_asks_for()
    {
        Answer(new ProcessResult(0, "", ""));
        var phases = new List<string>();

        var installation = await GitService.InstallPackageAsync(new Listener(phases), CancellationToken.None);

        Assert.NotNull(installation); // the git of this computer
        Assert.Equal(["pkexec apt-get install -y git"], _calls);
        Assert.Equal(["Installiere Git …"], phases);
    }

    [Fact]
    public async Task Closing_the_password_dialog_is_no_error()
    {
        Answer(new ProcessResult(126, "", "Error executing command as another user: Request dismissed"));

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => GitService.InstallPackageAsync(null, CancellationToken.None));

        Assert.Equal("Abgebrochen.", exception.Message);
    }

    [Fact]
    public async Task A_failure_names_the_command_for_the_terminal_and_the_reason()
    {
        Answer(new ProcessResult(100, "Reading package lists...\n", "E: Could not get lock\nE: Unable to locate package git\n"));

        var exception = await Assert.ThrowsAsync<BusinessException>(() => GitService.InstallPackageAsync(null, CancellationToken.None));

        Assert.Equal("Git ließ sich nicht installieren. Gib im Terminal „sudo apt-get install -y git“ ein. (E: Unable to locate package git)", exception.Message);
    }

    [Fact]
    public async Task A_program_that_ends_without_a_word_is_named_by_its_exit_code()
    {
        Answer(new ProcessResult(143, "", ""));

        var exception = await Assert.ThrowsAsync<BusinessException>(() => GitService.InstallPackageAsync(null, CancellationToken.None));

        Assert.EndsWith("(Fehler 143)", exception.Message);
    }

    /// <summary>pkexec has itself ended with the thread that started it, and a thread of the pool ends when it has nothing to do for a while.</summary>
    [Fact]
    public async Task The_question_for_the_password_gets_a_thread_that_stays()
    {
        bool? fromThePool = null;
        LinuxPackages.ReleaseForTests = "ID=ubuntu\n";
        ProcessRunner.ForTests = (_, _) =>
        {
            fromThePool ??= Thread.CurrentThread.IsThreadPoolThread;
            return new ProcessResult(0, "", "");
        };

        await GitService.InstallPackageAsync(null, CancellationToken.None);

        Assert.False(fromThePool);
    }

    [Fact]
    public async Task An_unknown_system_gets_no_command_but_the_way()
    {
        LinuxPackages.ReleaseForTests = "ID=nixos";
        ProcessRunner.ForTests = (_, _) => throw new InvalidOperationException("nothing may be started");

        var exception = await Assert.ThrowsAsync<BusinessException>(() => GitService.InstallPackageAsync(null, CancellationToken.None));

        Assert.Contains("Paketverwaltung", exception.Message);
    }

    /// <summary>The real thing, only on request: THIXGIT_LIVE_INSTALL=1 on a Linux without git whose system lets this user install programs.</summary>
    [Fact]
    public async Task On_request_the_package_manager_really_installs_git()
    {
        if (Environment.GetEnvironmentVariable("THIXGIT_LIVE_INSTALL") != "1")
        {
            return;
        }

        ProcessRunner.ForTests = null;
        Assert.Null(await GitService.LocateAsync());
        var installation = await GitService.InstallGitAsync(null);
        Assert.True(installation?.Version >= GitLocator.MinimumVersion);
    }

    private void Answer(ProcessResult result)
    {
        LinuxPackages.ReleaseForTests = "ID=ubuntu\nID_LIKE=debian\n";
        ProcessRunner.ForTests = (program, arguments) =>
        {
            _calls.Add(program + " " + string.Join(' ', arguments));
            return result;
        };
    }

    private sealed class Listener(List<string> phases) : IProgress<GitProgress>
    {
        public void Report(GitProgress value) => phases.Add(value.Phase);
    }
}
