using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The one way RepositoryService, ProfileService and AccountService write the store: stamp, save (pending for the cloud), tell the pages
/// (<see cref="DataEvents"/>) and wake the sync.
/// </summary>
internal static class DataWrites
{
    public static T Save<T>(T entity) where T : ThixGitEntity
    {
        var now = AppClock.Stamp();
        var stamped = entity with
        {
            CreateDate = entity.CreateDate == default ? now : entity.CreateDate,
            UpdateDate = now > entity.UpdateDate ? now : entity.UpdateDate.AddMilliseconds(1),
        };
        ThixGitStore.Save(stamped);
        DataEvents.Raise(EntityKinds.Of<T>(), stamped.Id);
        SyncService.Kick();
        return stamped;
    }

    /// <summary>Leaves a tombstone (newer than the record, so it wins in the cloud).</summary>
    public static void Delete<T>(T entity) where T : ThixGitEntity
    {
        var kind = EntityKinds.Of<T>();
        var now = AppClock.Stamp();
        ThixGitStore.Delete(kind, entity.Id, now > entity.UpdateDate ? now : entity.UpdateDate.AddMilliseconds(1), keepTombstone: true);
        DataEvents.Raise(kind, entity.Id);
        SyncService.Kick();
    }
}
