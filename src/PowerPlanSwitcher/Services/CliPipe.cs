using System.IO;
using System.IO.Pipes;
using System.Text;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// Named-pipe channel between a CLI invocation (a short-lived second process)
/// and the running tray instance. Line protocol: the client sends one command
/// line (see CliRequest.ToPipeLine), the server answers with one response
/// line ("error: …" on failure) and closes.
/// </summary>
public sealed class CliPipeServer : IDisposable
{
    /// <summary>
    /// Per-session pipe name. Named pipes are machine-global while the app is
    /// per-session (the single-instance mutex is Local\), so without the
    /// session id a CLI command could reach another user session's instance.
    /// </summary>
    public static string PipeName =>
        "PowerPlanSwitcher-Cli-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;

    private readonly Func<string, string> _handler;
    private Thread? _thread;
    private NamedPipeServerStream? _currentServer;
    private volatile bool _disposed;

    public CliPipeServer(Func<string, string> handler) => _handler = handler;

    public void Start()
    {
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "CliPipeServer",
        };
        _thread.Start();
    }

    /// <summary>Server pipe restricted to the current user (default DACL is broader).</summary>
    private static NamedPipeServerStream CreateServer()
    {
        try
        {
            var security = new System.IO.Pipes.PipeSecurity();
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (identity.User is { } user)
            {
                security.AddAccessRule(new System.IO.Pipes.PipeAccessRule(
                    user, System.IO.Pipes.PipeAccessRights.FullControl,
                    System.Security.AccessControl.AccessControlType.Allow));
            }

            return NamedPipeServerStreamAcl.Create(
                PipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
        }
        catch (Exception)
        {
            // ACL setup can fail on odd configurations; the session-scoped
            // name still keeps instances apart.
            return new NamedPipeServerStream(
                PipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte, PipeOptions.None);
        }
    }

    private void Loop()
    {
        while (!_disposed)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateServer();
                _currentServer = server;
                server.WaitForConnection();

                string? line;
                using (var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true))
                {
                    line = reader.ReadLine();
                }

                string response;
                try
                {
                    response = _handler(line ?? "");
                }
                catch (Exception ex)
                {
                    response = "error: " + ex.Message;
                }

                using (var writer = new StreamWriter(server, Encoding.UTF8, bufferSize: 1024, leaveOpen: true) { AutoFlush = true })
                {
                    writer.WriteLine(response);
                }

                server.Disconnect();
            }
            catch (Exception)
            {
                if (_disposed)
                {
                    break;
                }

                // Avoid a hot spin if pipe creation keeps failing.
                try { Thread.Sleep(50); } catch (Exception) { }
            }
            finally
            {
                try { server?.Dispose(); } catch (Exception) { }
                if (_currentServer == server)
                {
                    _currentServer = null;
                }
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _currentServer?.Dispose(); } catch (Exception) { }
        try { _thread?.Join(500); } catch (Exception) { }
    }
}

/// <summary>Client side of <see cref="CliPipeServer"/>.</summary>
public static class CliPipeClient
{
    /// <summary>Sends one command line; null when no instance is listening.</summary>
    public static string? TrySend(string line, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", CliPipeServer.PipeName, PipeDirection.InOut);
            client.Connect(timeoutMs);

            using (var writer = new StreamWriter(client, Encoding.UTF8, bufferSize: 1024, leaveOpen: true) { AutoFlush = true })
            {
                writer.WriteLine(line);
            }

            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);

            // If the app's UI thread is blocked (modal dialog), the server may
            // never answer; bound the wait instead of hanging the CLI forever.
            // A timed-out read is abandoned: the CLI process exits right after.
            Task<string?> read = reader.ReadLineAsync();
            return read.Wait(timeoutMs) ? read.Result : null;
        }
        catch (Exception)
        {
            // No running instance (pipe missing / timed out).
            return null;
        }
    }
}
