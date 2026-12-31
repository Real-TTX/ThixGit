using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace ThixGit.Core.Infrastructure;

/// <summary>
/// The bridge between git's askpass program and the running ThixGit (docs/CONCEPT.md, CLAUDE.md "Credentials").
/// <para>
/// Server: the app hosts one pipe per start with a random name (<see cref="Start"/>): Windows a named pipe with
/// <see cref="PipeOptions.CurrentUserOnly"/>, macOS/Linux a Unix socket in the user's temp folder (mode 0600; .NET checks the peer's user too).
/// One request per connection: a frame with "mode\nprompt" → a frame with the answer (or none). A frame is a 32-bit little-endian length and
/// that many UTF-8 bytes; length -1 = no answer. A hand-written format: nothing for the trimmer to cut.
/// </para>
/// <para>
/// Client (<see cref="RunClient"/>): git and ssh run GIT_ASKPASS/SSH_ASKPASS as a program with the prompt as its only argument. That program
/// is ThixGit's own executable; it recognises the call by <see cref="PipeVariable"/> in its environment (<see cref="IsInvocation"/>, before any
/// UI starts), asks the app through the pipe, prints the answer and a newline and ends with 0 – or prints nothing and ends with 1, so git
/// fails at once instead of waiting.
/// </para>
/// <para>
/// Credential helper (<see cref="RunCredentialHelper"/>): git runs "&lt;ThixGit&gt; --credential-helper get|store|erase" (configured per call by
/// CredentialService) with its credential protocol on standard input. For "get" the program sends "credential\n" + those lines through the
/// same pipe and prints the answer ("username=…\npassword=…\n") or nothing; "store" and "erase" are read and ignored (ThixGit keeps nothing
/// git hands it). It always ends with 0 – an empty answer lets git ask the next helper or askpass.
/// </para>
/// Never logs a prompt's answer.
/// </summary>
public sealed class AskpassPipe : IDisposable
{
    /// <summary>The pipe of the running app (in git's environment only).</summary>
    public const string PipeVariable = "THIXGIT_ASKPASS_PIPE";

    /// <summary><see cref="InteractiveMode"/> or <see cref="BackgroundMode"/> (background: only accounts answer, no dialog).</summary>
    public const string ModeVariable = "THIXGIT_ASKPASS_MODE";

    public const string InteractiveMode = "interactive";

    public const string BackgroundMode = "background";

    /// <summary>Optional first argument ("ThixGit --askpass &lt;prompt&gt;"); git itself passes only the prompt.</summary>
    public const string Argument = "--askpass";

    /// <summary>The first argument of git's credential helper call ("ThixGit --credential-helper get").</summary>
    public const string CredentialHelperArgument = "--credential-helper";

    /// <summary>The first line of a credential helper request on the pipe (an askpass request starts with its mode).</summary>
    internal const string CredentialRequestLine = "credential";

    private const int MaxFrameBytes = 64 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Tests: runs before an end of the pipe opens (a busy computer takes its time for it).</summary>
    internal static Action? OpeningForTests { get; set; }

    private readonly Func<string, bool, CancellationToken, Task<string?>> _answer;
    private readonly Func<string, CancellationToken, Task<string?>>? _credential;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listening;

    private AskpassPipe(string name, Func<string, bool, CancellationToken, Task<string?>> answer, Func<string, CancellationToken, Task<string?>>? credential)
    {
        Name = name;
        _answer = answer;
        _credential = credential;
        _listening = Task.Run(ListenAsync);
    }

    /// <summary>The pipe's name (Windows) or socket path (Unix) – the value of <see cref="PipeVariable"/>.</summary>
    public string Name { get; }

    /// <summary>
    /// Starts answering: <paramref name="answer"/>(prompt, interactive, cancellation) → the answer or null; <paramref name="credential"/>(git's
    /// credential request lines, cancellation) → what the helper prints or null (none: helper requests get no answer).
    /// </summary>
    public static AskpassPipe Start(Func<string, bool, CancellationToken, Task<string?>> answer, Func<string, CancellationToken, Task<string?>>? credential = null)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var name = OperatingSystem.IsWindows() ? $"thixgit-askpass-{id}" : Path.Combine(Path.GetTempPath(), $"thixgit-{id}");
        return new AskpassPipe(name, answer, credential);
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        _stop.Cancel();
        try
        {
            _listening.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.Delete(Name);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        _stop.Dispose();
    }

    // ---- client ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The program was started by git or ssh as askpass: the pipe variable is set and the first argument is the prompt (or
    /// <see cref="Argument"/>) – not one of ThixGit's own "--…" arguments (the sequence editor runs with the same environment).
    /// </summary>
    public static bool IsInvocation(string[] args, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (string.IsNullOrEmpty(environment(PipeVariable)) || args.Length == 0)
        {
            return false;
        }

        return args[0] == Argument || !args[0].StartsWith("--", StringComparison.Ordinal);
    }

    /// <summary>The askpass program: asks the app, writes the answer and '\n' as UTF-8 to <paramref name="output"/>. 0 = answered, 1 = not.</summary>
    public static int RunClient(string[] args, Stream output, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var pipe = environment(PipeVariable);
        if (string.IsNullOrEmpty(pipe))
        {
            return 1;
        }

        var words = args.Length > 0 && args[0] == Argument ? args[1..] : args;
        var prompt = string.Join(' ', words);
        var mode = environment(ModeVariable) == BackgroundMode ? BackgroundMode : InteractiveMode;
        try
        {
            var answer = AskAsync(pipe, prompt, mode, CancellationToken.None).GetAwaiter().GetResult();
            if (answer is null)
            {
                return 1;
            }

            var bytes = new UTF8Encoding(false).GetBytes(answer + "\n");
            output.Write(bytes);
            output.Flush();
            return 0;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException
                                              or InvalidDataException or DecoderFallbackException)
        {
            return 1;
        }
    }

    /// <summary>git started the program as its credential helper ("--credential-helper get") while ThixGit's pipe is in its environment.</summary>
    public static bool IsCredentialHelperInvocation(string[] args, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return args.Length > 0 && args[0] == CredentialHelperArgument && !string.IsNullOrEmpty(environment(PipeVariable));
    }

    /// <summary>
    /// The credential helper: reads git's request from <paramref name="input"/>; for "get" asks the app and writes its answer as UTF-8 to
    /// <paramref name="output"/>. Always 0 (an empty answer is git's "I don't know").
    /// </summary>
    public static int RunCredentialHelper(string[] args, Stream input, Stream output, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        string request;
        try
        {
            request = ReadRequest(input);
        }
        catch (Exception exception) when (exception is IOException or DecoderFallbackException or InvalidDataException)
        {
            return 0;
        }

        var pipe = environment(PipeVariable);
        if (args.Length < 2 || args[1] != "get" || string.IsNullOrEmpty(pipe))
        {
            return 0; // store / erase: ThixGit keeps nothing git hands it
        }

        try
        {
            var answer = AskAsync(pipe, CredentialRequestLine + "\n" + request, CancellationToken.None).GetAwaiter().GetResult();
            if (answer is not null)
            {
                output.Write(new UTF8Encoding(false).GetBytes(answer));
                output.Flush();
            }
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException
                                              or InvalidDataException or DecoderFallbackException)
        {
            // git shows a helper's error output: why ThixGit could not answer (never a secret)
            try
            {
                Console.Error.WriteLine($"ThixGit credential helper: no answer from ThixGit ({exception.GetType().Name}: {exception.Message})");
            }
            catch (IOException)
            {
            }
        }

        return 0;
    }

    /// <summary>git's request: lines up to an empty line or the end, at most one frame long.</summary>
    private static string ReadRequest(Stream input)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var request = new StringBuilder();
        while (reader.ReadLine() is { } line && line.Length > 0)
        {
            request.Append(line).Append('\n');
            if (request.Length > MaxFrameBytes / 2)
            {
                throw new InvalidDataException("credential request too long");
            }
        }

        return request.ToString();
    }

    /// <summary>One question to the app behind <paramref name="pipeName"/>; null = no answer.</summary>
    public static Task<string?> AskAsync(string pipeName, string prompt, string mode, CancellationToken cancellationToken) =>
        AskAsync(pipeName, mode + "\n" + prompt, cancellationToken);

    private static async Task<string?> AskAsync(string pipeName, string request, CancellationToken cancellationToken)
    {
        // Windows checks the server's owner itself (EnsureServerOfThisUser): .NET's CurrentUserOnly compares it with the token's *owner*,
        // which differs between an elevated ThixGit (owner Administrators) and a helper git starts through its sh (MSYS sets the user)
        var options = PipeOptions.Asynchronous | (OperatingSystem.IsWindows() ? PipeOptions.None : PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, options);
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connect.CancelAfter(ConnectTimeout);
            await client.ConnectAsync(connect.Token);
        }

        if (OperatingSystem.IsWindows())
        {
            EnsureServerOfThisUser(client);
        }

        await WriteFrameAsync(client, request, cancellationToken);
        return await ReadFrameAsync(client, cancellationToken);
    }

    /// <summary>Windows: the pipe must belong to this user (or, for an elevated user, to the Administrators the elevated ThixGit owns it as).</summary>
    [SupportedOSPlatform("windows")]
    private static void EnsureServerOfThisUser(NamedPipeClientStream client)
    {
        var owner = client.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        using var identity = WindowsIdentity.GetCurrent();
        if (!IsTrustedOwner(owner, identity.User, identity.Owner, new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)))
        {
            throw new UnauthorizedAccessException("The askpass pipe belongs to another user.");
        }
    }

    /// <summary>
    /// Whom the pipe may belong to: this user, the owner this process's token gives new objects, or – when this user is an elevated
    /// administrator – the Administrators group (only an administrator can create an object owned by it). Never another user.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static bool IsTrustedOwner(SecurityIdentifier? owner, SecurityIdentifier? user, SecurityIdentifier? tokenOwner, bool isElevatedAdministrator) =>
        owner is not null
        && (owner == user || owner == tokenOwner || (isElevatedAdministrator && owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)));

    // ---- server ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// One end of the pipe waits at any time. On Unix all of them share one listening socket, which closes with the last of them, and with it the
    /// questions that wait in its queue: so the next one is there before the question that just came is answered (an answer can be quicker than
    /// this loop; two of git's processes asked at once, and one of them got none).
    /// </summary>
    private async Task ListenAsync()
    {
        var waiting = await OpenAsync();
        while (waiting is not null)
        {
            var server = waiting;
            var isConnected = false;
            try
            {
                await server.WaitForConnectionAsync(_stop.Token);
                isConnected = true;
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync();
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // another user, or gone again
            }

            waiting = TryOpen();
            if (isConnected)
            {
                _ = Task.Run(() => ServeAsync(server));
            }
            else
            {
                await server.DisposeAsync();
            }

            waiting ??= await OpenAsync();
        }
    }

    /// <summary>An end of the pipe where none waits (its socket is a new one), tried again every second; null once this stops.</summary>
    private async Task<NamedPipeServerStream?> OpenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            if (TryOpen() is { } server)
            {
                RestrictSocket();
                return server;
            }

            await DelayAsync(TimeSpan.FromSeconds(1));
        }

        return null;
    }

    private NamedPipeServerStream? TryOpen()
    {
        OpeningForTests?.Invoke();
        try
        {
            return new NamedPipeServerStream(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"askpass: the pipe could not be opened ({exception.Message})");
            return null;
        }
    }

    private async Task ServeAsync(NamedPipeServerStream server)
    {
        await using (server)
        {
            try
            {
                string? request;
                using (var reading = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    reading.CancelAfter(RequestTimeout);
                    request = await ReadFrameAsync(server, reading.Token);
                }

                if (request is null)
                {
                    return;
                }

                var newline = request.IndexOf('\n');
                var mode = newline < 0 ? InteractiveMode : request[..newline];
                var prompt = newline < 0 ? request : request[(newline + 1)..];
                string? answer;
                try
                {
                    answer = mode == CredentialRequestLine
                        ? _credential is null ? null : await _credential(prompt, _stop.Token)
                        : await _answer(prompt, mode != BackgroundMode, _stop.Token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Log.Warning($"askpass: no answer ({exception.GetType().Name})");
                    answer = null;
                }

                await WriteFrameAsync(server, answer, _stop.Token);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException
                                                  or DecoderFallbackException)
            {
                // the askpass program went away (git cancelled) or sent nonsense
            }
        }
    }

    /// <summary>Unix: the socket only for this user (the temp folder of macOS is the user's own already).</summary>
    private void RestrictSocket()
    {
        if (OperatingSystem.IsWindows() || !File.Exists(Name))
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(Name, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"askpass: the socket could not be restricted ({exception.Message})");
        }
    }

    private async Task DelayAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _stop.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- frames ----------------------------------------------------------------------------------------------------

    internal static async Task WriteFrameAsync(Stream stream, string? text, CancellationToken cancellationToken)
    {
        var bytes = text is null ? [] : new UTF8Encoding(false).GetBytes(text);
        var frame = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, text is null ? -1 : bytes.Length);
        bytes.CopyTo(frame, 4);
        await stream.WriteAsync(frame, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    internal static async Task<string?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length == -1)
        {
            return null;
        }

        if (length < 0 || length > MaxFrameBytes)
        {
            throw new InvalidDataException("askpass frame too long");
        }

        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
    }
}
