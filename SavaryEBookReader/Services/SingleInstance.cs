using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace SavaryEBookReader.Services;

/// <summary>
/// Keeps the reader to one copy per Windows user.
///
/// The first copy claims a named mutex and listens on a named pipe.
/// A second copy (started by double-clicking an .epub, for example)
/// finds the mutex taken, sends its file path through the pipe, and exits.
/// The first copy then opens that book.
/// </summary>
public static class SingleInstance
{
    // Includes the user's security ID (SID): each Windows user gets their own
    // reader, and one user's copy never receives another user's files.
    private static readonly string Id =
        "SavaryEBookReader-" + (WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName);

    // "Local\" = visible only within this sign-in session.
    private static readonly string MutexName = @"Local\" + Id;
    private static readonly string PipeName = Id;

    private static Mutex? _mutex;
    private static CancellationTokenSource? _listenCts;

    /// <summary>
    /// True if this is the first copy of the app. False if another one is running.
    /// </summary>
    public static bool TryBecomePrimary()
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (createdNew)
        {
            _mutex = mutex;
            return true;
        }

        mutex.Dispose();
        return false;
    }

    /// <summary>
    /// Sends a file path to the running copy (null = "just come to the front").
    /// False if it couldn't be reached: the caller should then start normally.
    /// </summary>
    public static bool SendToPrimary(string? path)
    {
        try
        {
            // Windows only lets the app you're using bring a window to the front.
            // That's us right now, so pass the permission on to the running copy.
            AllowSetForegroundWindow(ASFW_ANY);

            using var pipe = new NamedPipeClientStream(
                ".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);

            // Waits up to 3 s: the first copy may still be starting up.
            pipe.Connect(timeout: 3000);

            using var writer = new StreamWriter(pipe, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.WriteLine(path ?? "");
            writer.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Starts listening (on a background thread) for paths sent by later copies.
    /// onMessage receives the path, or null for "just come to the front".
    /// It runs on the background thread: pass the work on to the UI thread.
    /// </summary>
    public static void StartListening(Action<string?> onMessage)
    {
        _listenCts = new CancellationTokenSource();
        CancellationToken token = _listenCts.Token;
        _ = Task.Run(() => ListenLoopAsync(onMessage, token));
    }

    /// <summary>Stops listening and gives up the mutex. Call on exit.</summary>
    public static void Stop()
    {
        _listenCts?.Cancel();

        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { } // not owned by this thread: harmless
            _mutex.Dispose();
            _mutex = null;
        }
    }

    private static async Task ListenLoopAsync(Action<string?> onMessage, CancellationToken token)
    {
        // One message per connection, then wait for the next.
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(token);

                // Don't let a stuck sender block the pipe: give it 5 seconds.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));

                using var reader = new StreamReader(server, Encoding.UTF8);
                string? line = await reader.ReadLineAsync(timeout.Token);

                onMessage(string.IsNullOrWhiteSpace(line) ? null : line.Trim());
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return; // app is closing
            }
            catch (OperationCanceledException)
            {
                // That sender timed out; wait for the next one.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Broken connection, or the pipe is briefly unavailable.
                // Pause so a repeating error can't spin the CPU.
                await Task.Delay(500, CancellationToken.None);
            }
        }
    }

    // ---- Windows API --------------------------------------------------------

    private const int ASFW_ANY = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}