using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// macOS Keychain through the Security framework itself (SecItemAdd / SecItemUpdate / SecItemCopyMatching / SecItemDelete, generic
/// passwords): the secret never leaves the ThixGit process – no /usr/bin/security with the token in its arguments (visible in the process
/// list and in the command-line logs of process monitors), and the item is created by ThixGit, so its access list trusts ThixGit and not
/// /usr/bin/security (any script could otherwise read it back with "security find-generic-password -w" without a prompt). Plain P/Invoke
/// of C functions and constants looked up with <see cref="NativeLibrary"/> – nothing for the trimmer to cut.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacKeychain
{
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8Encoding = 0x08000100; // kCFStringEncodingUTF8

    public const int Success = 0;
    public const int DuplicateItem = -25299;
    public const int ItemNotFound = -25300;
    public const int InteractionNotAllowed = -25308;

    private static readonly Lazy<Constants> Names = new(Constants.Load);

    /// <summary>Stores (adds or replaces) the generic password <paramref name="service"/>/<paramref name="account"/>.</summary>
    public static void Save(string service, string account, string secret)
    {
        using var scope = new Scope();
        var names = Names.Value;
        var data = scope.Add(CFDataCreate(IntPtr.Zero, Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetByteCount(secret)));
        var attributes = scope.Dictionary(
            (names.Class, names.ClassGenericPassword),
            (names.Service, scope.String(service)),
            (names.Account, scope.String(account)),
            (names.Label, scope.String(service)),
            (names.ValueData, data));
        var status = SecItemAdd(attributes, IntPtr.Zero);
        if (status == DuplicateItem)
        {
            var query = Query(scope, service, account);
            var change = scope.Dictionary((names.ValueData, data));
            status = SecItemUpdate(query, change);
        }

        if (status != Success)
        {
            throw new InvalidOperationException($"Keychain: the secret could not be stored ({status})");
        }
    }

    /// <summary>The secret, null when there is none.</summary>
    public static string? Read(string service, string account)
    {
        using var scope = new Scope();
        var names = Names.Value;
        var query = scope.Dictionary(
            (names.Class, names.ClassGenericPassword),
            (names.Service, scope.String(service)),
            (names.Account, scope.String(account)),
            (names.ReturnData, names.True),
            (names.MatchLimit, names.MatchLimitOne));
        var status = SecItemCopyMatching(query, out var result);
        if (status == ItemNotFound)
        {
            return null;
        }

        if (status != Success || result == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Keychain: the secret could not be read ({status})");
        }

        scope.Add(result);
        var length = checked((int)CFDataGetLength(result));
        var bytes = new byte[length];
        if (length > 0)
        {
            Marshal.Copy(CFDataGetBytePtr(result), bytes, 0, length);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Removes the secret; true when there was one.</summary>
    public static bool Delete(string service, string account)
    {
        using var scope = new Scope();
        var status = SecItemDelete(Query(scope, service, account));
        if (status is not (Success or ItemNotFound))
        {
            throw new InvalidOperationException($"Keychain: the secret could not be removed ({status})");
        }

        return status == Success;
    }

    private static IntPtr Query(Scope scope, string service, string account)
    {
        var names = Names.Value;
        return scope.Dictionary(
            (names.Class, names.ClassGenericPassword),
            (names.Service, scope.String(service)),
            (names.Account, scope.String(account)));
    }

    /// <summary>The CoreFoundation objects of one call, released at its end.</summary>
    private sealed class Scope : IDisposable
    {
        private readonly List<IntPtr> _objects = [];

        public IntPtr Add(IntPtr value)
        {
            if (value == IntPtr.Zero)
            {
                throw new InvalidOperationException("Keychain: CoreFoundation returned nothing");
            }

            _objects.Add(value);
            return value;
        }

        public IntPtr String(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return Add(CFStringCreateWithBytes(IntPtr.Zero, bytes, bytes.Length, Utf8Encoding, 0));
        }

        public IntPtr Dictionary(params (IntPtr Key, IntPtr Value)[] entries)
        {
            var names = Names.Value;
            return Add(CFDictionaryCreate(IntPtr.Zero, entries.Select(entry => entry.Key).ToArray(), entries.Select(entry => entry.Value).ToArray(),
                entries.Length, names.KeyCallBacks, names.ValueCallBacks));
        }

        public void Dispose()
        {
            for (var index = _objects.Count - 1; index >= 0; index--)
            {
                CFRelease(_objects[index]);
            }

            _objects.Clear();
        }
    }

    /// <summary>The framework's constants (CFStringRef globals, kCFBooleanTrue, the dictionary callbacks).</summary>
    private sealed record Constants(
        IntPtr Class,
        IntPtr ClassGenericPassword,
        IntPtr Service,
        IntPtr Account,
        IntPtr Label,
        IntPtr ValueData,
        IntPtr ReturnData,
        IntPtr MatchLimit,
        IntPtr MatchLimitOne,
        IntPtr True,
        IntPtr KeyCallBacks,
        IntPtr ValueCallBacks)
    {
        public static Constants Load()
        {
            var security = NativeLibrary.Load(SecurityFramework);
            var coreFoundation = NativeLibrary.Load(CoreFoundationFramework);
            IntPtr Value(IntPtr library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
            return new Constants(
                Value(security, "kSecClass"),
                Value(security, "kSecClassGenericPassword"),
                Value(security, "kSecAttrService"),
                Value(security, "kSecAttrAccount"),
                Value(security, "kSecAttrLabel"),
                Value(security, "kSecValueData"),
                Value(security, "kSecReturnData"),
                Value(security, "kSecMatchLimit"),
                Value(security, "kSecMatchLimitOne"),
                Value(coreFoundation, "kCFBooleanTrue"),
                NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks"),
                NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks"));
        }
    }

    [DllImport(SecurityFramework)]
    private static extern int SecItemAdd(IntPtr attributes, IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

    [DllImport(SecurityFramework)]
    private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemDelete(IntPtr query);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint count, IntPtr keyCallBacks, IntPtr valueCallBacks);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFStringCreateWithBytes(IntPtr allocator, byte[] bytes, nint length, uint encoding, byte isExternalRepresentation);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

    [DllImport(CoreFoundationFramework)]
    private static extern nint CFDataGetLength(IntPtr data);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFDataGetBytePtr(IntPtr data);

    [DllImport(CoreFoundationFramework)]
    private static extern void CFRelease(IntPtr value);
}
