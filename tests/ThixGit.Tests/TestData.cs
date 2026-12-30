using MatCloud.Contract;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Platform;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixGit.Tests;

/// <summary>
/// Every test gets its own data folder (its own computer: settings, store), a token store in memory and no machine policies. Nothing a test
/// does touches the real settings, the Keychain, the registry, a browser or a program of the system; the sync is stopped at the end.
/// </summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        UiTestApp.BeginTest();
        Folder = Path.Combine(Path.GetTempPath(), "thixgit-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        ThixGitStore.Close();
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = _ => { }; // never a real browser or folder
        FileSystemActions.ForTests = (_, _) => { };
        SyncService.ResetForTests();
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        AppInfo.Pin("1.0.0", "release", 1, "ANNA-PC");
    }

    public string Folder { get; }

    public void Dispose()
    {
        try
        {
            UiTestApp.CloseWindows();
        }
        finally
        {
            Restore();
        }
    }

    private void Restore()
    {
        SyncService.Stop();
        ProcessRunner.ForTests = null;
        ThixGitStore.Close();
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = null;
        FileSystemActions.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppClock.Pin(null);
        AppInfo.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a file still open by a failed test: the temp folder cleans itself
        }
    }
}
