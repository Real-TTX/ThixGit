using System.Runtime.InteropServices;
using System.Text;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// macOS/Linux: a folder as git writes it – every symbolic link resolved (realpath(3)). git prints real paths (`rev-parse --show-toplevel`,
/// `worktree list`), while the user, the temp folder or a setting may name the same folder through a link: on macOS `/var`, `/tmp` and
/// `/etc` are links into `/private`, `$TMPDIR` is `/var/folders/…`, and a code folder may be a link to another volume. A path that does not
/// exist (yet) keeps its missing tail after the deepest existing folder, resolved. Windows: unchanged (no links resolved – junctions and
/// subst drives stay as the user named them).
/// </summary>
internal static class RealPath
{
    private const string MacLibrary = "/usr/lib/libSystem.dylib";
    private const string LinuxLibrary = "libc";

    /// <summary>Larger than PATH_MAX of macOS (1024) and Linux (4096 with the terminating zero).</summary>
    private const int BufferSize = 4096 + 1;

    /// <summary>The real path of a full path (Unix); the path itself on Windows or when it cannot be resolved.</summary>
    public static string Resolve(string fullPath)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrEmpty(fullPath) || !Path.IsPathRooted(fullPath))
        {
            return fullPath;
        }

        var existing = fullPath;
        var missing = new Stack<string>();
        while (true)
        {
            if (Native(existing) is { } real)
            {
                foreach (var name in missing)
                {
                    real = Path.Combine(real, name);
                }

                return Path.TrimEndingDirectorySeparator(real);
            }

            var parent = Path.GetDirectoryName(existing);
            if (string.IsNullOrEmpty(parent) || parent == existing)
            {
                return fullPath;
            }

            missing.Push(Path.GetFileName(existing));
            existing = parent;
        }
    }

    /// <summary>realpath(3) of an existing path; null when it does not exist or cannot be read.</summary>
    private static string? Native(string path)
    {
        var buffer = new byte[BufferSize];
        try
        {
            var result = OperatingSystem.IsMacOS() ? MacRealPath(path, buffer) : LinuxRealPath(path, buffer);
            if (result == IntPtr.Zero)
            {
                return null;
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }

        var length = Array.IndexOf(buffer, (byte)0);
        return length <= 0 ? null : Encoding.UTF8.GetString(buffer, 0, length);
    }

    [DllImport(MacLibrary, EntryPoint = "realpath")]
    private static extern IntPtr MacRealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] resolved);

    [DllImport(LinuxLibrary, EntryPoint = "realpath")]
    private static extern IntPtr LinuxRealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] resolved);
}
