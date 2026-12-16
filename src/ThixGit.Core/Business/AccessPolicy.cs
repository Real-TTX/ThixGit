using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes or runs something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict ThixGit with machine policies:
///   Windows: HKLM\SOFTWARE\Policies\ThixGit (switches: DWORD 1; lists: REG_MULTI_SZ or a REG_SZ separated by ';')
///   macOS:   a configuration profile for the domain info.schmoldt.thixgit (/Library/Managed Preferences; switches: true or 1; lists: an array
///            of strings or a string separated by ';')
/// Policies:
///   LockConfiguration   the settings, repositories, profiles and accounts are read-only
///   DisableCloud        no connection to MatCloud (nothing leaves the computer)
///   DisableUpdates      no update check, no update installation
///   DisableNetwork      no fetch, pull, push or clone and no hoster (ThixGit works only with what is on the computer)
///   DisableForcePush    no push with --force / --force-with-lease
///   ProtectedBranches   a list of branch names (a trailing '*' matches the rest: "release/*"): no force push, no deleting, no reset of
///                       pushed commits there
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.thixgit";

    private const string PolicyKeyPath = @"SOFTWARE\Policies\ThixGit";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static Func<string, IReadOnlyList<string>> _readPolicyList = ReadMachinePolicyList;

    private static (DateTime Written, Dictionary<string, JsonElement> Values) _macPolicies = (DateTime.MinValue, []);

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool IsNetworkDisabled => _readPolicy("DisableNetwork");

    public static bool IsForcePushDisabled => _readPolicy("DisableForcePush");

    /// <summary>The branches an administrator protected (names or patterns ending in '*'; empty: none).</summary>
    public static IReadOnlyList<string> ProtectedBranches => _readPolicyList("ProtectedBranches");

    /// <summary>Whether a branch (a short name like "main" or "release/1.2") is protected.</summary>
    public static bool IsBranchProtected(string branchName)
    {
        if (string.IsNullOrWhiteSpace(branchName))
        {
            return false;
        }

        var name = branchName.Trim();
        return ProtectedBranches.Any(pattern => pattern.EndsWith('*')
            ? name.StartsWith(pattern[..^1], StringComparison.Ordinal)
            : string.Equals(name, pattern, StringComparison.Ordinal));
    }

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).", "The settings were locked by an administrator (policy LockConfiguration)."));
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException(T("Die Cloud-Synchronisierung wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).", "Cloud sync was turned off by an administrator (policy DisableCloud)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).", "Updates were turned off by an administrator (policy DisableUpdates)."));
        }
    }

    /// <summary>Fetch, pull, push, clone and every call to a hoster check this first.</summary>
    public static void EnsureNetworkAllowed()
    {
        if (IsNetworkDisabled)
        {
            throw new BusinessException(T("Verbindungen ins Netzwerk (Abrufen, Pull, Push, Klonen, Hoster) wurden von einem Administrator gesperrt (Richtlinie DisableNetwork).", "Network connections (fetch, pull, push, clone, hosters) were locked by an administrator (policy DisableNetwork)."));
        }
    }

    /// <summary>A push with force to <paramref name="branchName"/>: neither switched off nor to a protected branch.</summary>
    public static void EnsureForcePushAllowed(string branchName)
    {
        if (IsForcePushDisabled)
        {
            throw new BusinessException(T("Push mit Force wurde von einem Administrator deaktiviert (Richtlinie DisableForcePush).", "Force push was turned off by an administrator (policy DisableForcePush)."));
        }

        if (IsBranchProtected(branchName))
        {
            throw new BusinessException(F("Der Branch „{0}“ ist geschützt: kein Push mit Force (Richtlinie ProtectedBranches).", "The branch “{0}” is protected: no force push (policy ProtectedBranches).", branchName));
        }
    }

    /// <summary>Deleting a branch, or resetting it to before pushed commits: not on a protected branch.</summary>
    public static void EnsureBranchChangeAllowed(string branchName)
    {
        if (IsBranchProtected(branchName))
        {
            throw new BusinessException(F("Der Branch „{0}“ ist geschützt: Löschen und Zurücksetzen sind gesperrt (Richtlinie ProtectedBranches).", "The branch “{0}” is protected: delete and reset are locked (policy ProtectedBranches).", branchName));
        }
    }

    /// <summary>Tests replace the registry with their own answers (switches and, optionally, lists).</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader, Func<string, IReadOnlyList<string>>? listReader = null)
    {
        _readPolicy = reader ?? ReadMachinePolicy;
        _readPolicyList = listReader ?? (reader is null ? ReadMachinePolicyList : _ => []);
    }

    /// <summary>A list value as it is written: one entry per line of a REG_MULTI_SZ, or one string separated by ';'.</summary>
    internal static IReadOnlyList<string> ParseList(IEnumerable<string> values) =>
        values.SelectMany(value => value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(entry => entry.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().TryGetValue(name, out var value) &&
               (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number == 1));
    }

    private static IReadOnlyList<string> ReadMachinePolicyList(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicyList(name);
        }

        if (!OperatingSystem.IsMacOS() || !ReadMacPolicies().TryGetValue(name, out var value))
        {
            return [];
        }

        return value.ValueKind switch
        {
            JsonValueKind.Array => ParseList(value.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.String).Select(entry => entry.GetString()!)),
            JsonValueKind.String => ParseList([value.GetString()!]),
            _ => [],
        };
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> ReadWindowsPolicyList(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) switch
        {
            string[] lines => ParseList(lines),
            string text => ParseList([text]),
            _ => [],
        };
    }

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, JsonElement> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, JsonElement>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.Clone();
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}
