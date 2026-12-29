namespace ThixGit.Core.Infrastructure;

/// <summary>
/// The package manager of a Linux system, by its /etc/os-release: the command that installs a package without asking back. It needs the rights of the
/// administrator (pkexec: the system asks for the password in its own dialog). None on a system ThixGit does not know, or one whose programs do not come
/// as single packages (NixOS, Fedora Silverblue).
/// </summary>
internal static class LinuxPackages
{
    /// <summary>Tests: the /etc/os-release of another system.</summary>
    internal static string? ReleaseForTests { get; set; }

    /// <summary>The program and its arguments; null when this system has no package manager ThixGit knows.</summary>
    public static IReadOnlyList<string>? InstallCommand(string package)
    {
        if (ReleaseForTests is { } release)
        {
            return InstallCommand(package, release);
        }

        if (!OperatingSystem.IsLinux() || File.Exists("/run/ostree-booted"))
        {
            return null;
        }

        try
        {
            return InstallCommand(package, File.ReadAllText("/etc/os-release"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string>? InstallCommand(string package, string release)
    {
        // ID=linuxmint, ID_LIKE="ubuntu debian": the system itself first, then what it is made of
        var families = release.Split('\n')
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim() is "ID" or "ID_LIKE")
            .SelectMany(parts => parts[1].Trim().Trim('"', '\'').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        foreach (var family in families)
        {
            switch (family)
            {
                case "debian" or "ubuntu":
                    return ["apt-get", "install", "-y", package];
                case "fedora" or "rhel" or "centos":
                    return ["dnf", "install", "-y", package];
                case "suse" or "opensuse":
                    return ["zypper", "--non-interactive", "install", package];
                case "arch":
                    return ["pacman", "-S", "--noconfirm", "--needed", package];
            }
        }

        return null;
    }
}
