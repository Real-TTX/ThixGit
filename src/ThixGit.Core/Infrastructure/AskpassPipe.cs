using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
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

    private const int MaxFrameBytes = 64 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly Func<string, bool, CancellationToken, Task<string?>> _answer;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _listening;

    private AskpassPipe(string name, Func<string, bool, CancellationToken, Task<string?>> answer)
    {
        Name = name;
        _answer = answer;
        _listening = Task.Run(ListenAsync);
    }

    /// <summary>The pipe's name (Windows) or socket path (Unix) – the value of <see cref="PipeVariable"/>.</summary>
    public string Name { get; }

    /// <summary>Starts answering: <paramref name="answer"/>(prompt, interactive, cancellation) → the answer or null.</summary>
    public static AskpassPipe Start(Func<string, bool, CancellationToken, Task<string?>> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var name = OperatingSystem.IsWindows() ? $"thixgit-askpass-{id}" : Path.Combine(Path.GetTempPath(), $"thixgit-{id}");
        return new AskpassPipe(name, answer);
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

    /// <summary>One question to the app behind <paramref name="pipeName"/>; null = no answer.</summary>
    public static async Task<string?> AskAsync(string pipeName, string prompt, string mode, CancellationToken cancellationToken)
    {
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connect.CancelAfter(ConnectTimeout);
            await client.ConnectAsync(connect.Token);
        }

        await WriteFrameAsync(client, mode + "\n" + prompt, cancellationToken);
        return await ReadFrameAsync(client, cancellationToken);
    }

    // ---- server ----------------------------------------------------------------------------------------------------

    private async Task ListenAsync()
    {
        var first = true;
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"askpass: the pipe could not be opened ({exception.Message})");
                await DelayAsync(TimeSpan.FromSeconds(1));
                continue;
            }

            if (first)
            {
                first = false;
                RestrictSocket();
            }

            try
            {
                await server.WaitForConnectionAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync();
                break;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await server.DisposeAsync();
                continue;
            }

            _ = Task.Run(() => ServeAsync(server));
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
                    answer = await _answer(prompt, mode != BackgroundMode, _stop.Token);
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
