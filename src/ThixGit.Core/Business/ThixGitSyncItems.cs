using MatCloud.Contract;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// ThixGit's items in the general sync of MatCloud (app <see cref="AppInfo.CloudAppId"/>): the repositories (collection "repositories"), the
/// profiles ("profiles"), the accounts ("accounts") and the project folders ("folders"), key = the GUID of the row, data = the record as JSON
/// – the same JSON the store keeps. Repositories and project folders have a folder per computer: only that computer changes its own entry.
/// The last writer wins by UpdatedAt (MatCloud's rule). No secret is in an item: the token of an account stays in SecretService on its
/// computer, bound to the address it was typed for (AccountService.Token) – an account whose address or kind changes elsewhere does not take
/// it along. An account from the cloud must have a known kind and a valid http(s) address (kept normalized); a deleted account takes its
/// token here with it.
/// </summary>
internal static class ThixGitSyncItems
{
    /// <summary>The item for a pending row (null when the row is gone meanwhile or too large for the cloud).</summary>
    public static SyncItemDto? ToItem(PendingRow row)
    {
        var collection = EntityKinds.Collection(row.Kind);
        var key = row.Id.ToString("D");
        if (row.IsDeleted)
        {
            return new SyncItemDto { Collection = collection, Key = key, UpdatedAt = row.ClientUpdateDate, IsDeleted = true };
        }

        var data = ThixGitStore.ReadData(row.Kind, row.Id);
        if (data is null || data.Length > SyncContract.MaxDataLength)
        {
            return null;
        }

        return new SyncItemDto { Collection = collection, Key = key, Data = data, UpdatedAt = row.ClientUpdateDate };
    }

    /// <summary>The order items of the cloud are applied in (profiles, accounts and folders before the repositories that name them).</summary>
    public static int OrderOf(SyncItemDto item) => EntityKinds.FromCollection(item.Collection) is { } kind ? EntityKinds.SyncOrder(kind) : int.MaxValue;

    /// <summary>Applies an item of the cloud here (when it is newer than what this computer has).</summary>
    public static void Apply(SyncItemDto item)
    {
        if (EntityKinds.FromCollection(item.Collection) is not { } kind || !Guid.TryParse(item.Key, out var id))
        {
            return;
        }

        var local = ThixGitStore.StateOf(kind, id);
        if (local is { } known && known.Updated >= item.UpdatedAt)
        {
            return;
        }

        if (item.IsDeleted || item.Data is null)
        {
            if (local is { IsDeleted: false })
            {
                ThixGitStore.Delete(kind, id, AppClock.Stamp(), keepTombstone: false);
                DataEvents.Raise(kind, id, isRemote: true);
            }

            if (kind == EntityKind.Account)
            {
                SecretService.Forget(HostingAccount.SecretKeyOf(id)); // deleted on another computer: its token goes here too
            }

            return;
        }

        if (ThixGitStore.Deserialize(kind, item.Data) is not { } entity || entity.Id != id)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read");
            return;
        }

        if (entity is HostingAccount account)
        {
            if (ValidAccount(account) is not { } valid)
            {
                Log.Warning($"Sync: account {item.Key} has no valid kind or address – not taken");
                return;
            }

            entity = valid;
        }

        ThixGitEntity? merged = entity switch
        {
            RepositoryRecord repository => KeepOwnFolder(repository, id),
            RepositoryFolder folder => KeepOwnFolder(folder, id),
            _ => null,
        };
        if (merged is not null)
        {
            // the other computer did not know this computer's folder (changed while both were apart): keep it and send it up again
            var stamp = AppClock.Stamp();
            ThixGitStore.Save(merged with { UpdateDate = stamp > item.UpdatedAt ? stamp : item.UpdatedAt.AddMilliseconds(1) }, SyncState.Pending);
            DataEvents.Raise(kind, id, isRemote: true);
            return;
        }

        ThixGitStore.Save(entity with { UpdateDate = item.UpdatedAt }, SyncState.Synced);
        DataEvents.Raise(kind, id, isRemote: true);
    }

    /// <summary>An account of the cloud as AccountService would keep it (a defined kind, the address normalized); null when it is not valid.</summary>
    private static HostingAccount? ValidAccount(HostingAccount account)
    {
        if (!Enum.IsDefined(account.Kind))
        {
            return null;
        }

        try
        {
            return account with { BaseUrl = AccountService.NormalizeBaseUrl(account.BaseUrl ?? "", account.Kind) };
        }
        catch (BusinessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Only this computer changes its own entry in <see cref="RepositoryRecord.Paths"/>: when an incoming record has another one (none, or an
    /// older folder), the record with this computer's entry as it is here; null when they agree.
    /// </summary>
    private static RepositoryRecord? KeepOwnFolder(RepositoryRecord incoming, Guid id)
    {
        if (ThixGitStore.Find<RepositoryRecord>(id) is not { } local)
        {
            return null;
        }

        var computer = SettingsService.ComputerId;
        return MergedPaths(local.PathOn(computer), incoming.PathOn(computer), incoming.Paths, computer) is { } paths ? incoming with { Paths = paths } : null;
    }

    /// <summary>The same rule for a project folder's <see cref="RepositoryFolder.Paths"/>.</summary>
    private static RepositoryFolder? KeepOwnFolder(RepositoryFolder incoming, Guid id)
    {
        if (ThixGitStore.Find<RepositoryFolder>(id) is not { } local)
        {
            return null;
        }

        var computer = SettingsService.ComputerId;
        return MergedPaths(local.PathOn(computer), incoming.PathOn(computer), incoming.Paths, computer) is { } paths ? incoming with { Paths = paths } : null;
    }

    /// <summary>The incoming folders with this computer's entry as it is here (null: they agree already).</summary>
    private static Dictionary<Guid, string>? MergedPaths(string? here, string? incomingHere, IReadOnlyDictionary<Guid, string> incoming, Guid computer)
    {
        if (here == incomingHere)
        {
            return null;
        }

        var paths = new Dictionary<Guid, string>(incoming);
        if (here is null)
        {
            paths.Remove(computer);
        }
        else
        {
            paths[computer] = here;
        }

        return paths;
    }
}
