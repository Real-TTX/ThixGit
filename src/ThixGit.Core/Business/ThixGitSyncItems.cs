using MatCloud.Contract;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// ThixGit's items in the general sync of MatCloud (app <see cref="AppInfo.CloudAppId"/>): the repositories (collection "repositories"), the
/// profiles ("profiles") and the accounts ("accounts"), key = the GUID of the row, data = the record as JSON – the same JSON the store keeps.
/// The last writer wins by UpdatedAt (MatCloud's rule). No secret is in an item: the token of an account stays in SecretService on its
/// computer.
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

    /// <summary>The order items of the cloud are applied in (profiles and accounts before the repositories that name them).</summary>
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

            return;
        }

        if (ThixGitStore.Deserialize(kind, item.Data) is not { } entity || entity.Id != id)
        {
            Log.Warning($"Sync: item {item.Collection}/{item.Key} could not be read");
            return;
        }

        ThixGitStore.Save(entity with { UpdateDate = item.UpdatedAt }, SyncState.Synced);
        DataEvents.Raise(kind, id, isRemote: true);
    }
}
