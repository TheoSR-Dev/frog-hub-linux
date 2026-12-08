using System;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FrogHub.Services;

/// <summary>
/// Cross-platform single-instance lock & CLI IPC channel.
/// Allows a second invocation (e.g. `FROG --toggle-hud`, `FROG --radial`, `FROG --capture`, `FROG --ptt-toggle`)
/// to forward commands to the running instance — especially valuable for Wayland global shortcuts.
/// </summary>
public sealed class SingleInstanceIpcService : IDisposable
{
    private const string WindowsPipeName = "FrogHub_SingleInstance_IPC_v1";
    private const string SingleInstanceMutexName = @"Local\FrogHub_SingleInstance_Mutex";

    private Mutex? _windowsMutex;
    private FileStream? _linuxLockFile;
    private Socket? _unixListener;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public event Action<string>? CommandReceived;

    public static string LinuxSocketPath
    {
        get
        {
            var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var baseDir = !string.IsNullOrWhiteSpace(runtimeDir) && Directory.Exists(runtimeDir)
                ? runtimeDir
                : Path.GetTempPath();
            var user = Environment.UserName;
            return Path.Combine(baseDir, $"froghub-{user}.sock");
        }
    }

    private static string LinuxLockFilePath => LinuxSocketPath + ".lock";

    public static string BuildCommandFromArgs(string[] args)
    {
        if (args.Length == 0)
        {
            return "show-hud";
        }

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i].Trim().ToLowerInvariant();
            switch (arg)
            {
                case "--toggle-hud":
                case "--hud":
                    return "toggle-hud";
                case "--show-hud":
                    return "show-hud";
                case "--command-center":
                case "--cmd":
                    return "command-center";
                case "--radial":
                case "--wheel":
                    return "radial";
                case "--capture":
                    return "capture";
                case "--ptt":
                case "--ptt-toggle":
                    return "ptt-toggle";
                case "--ptt-start":
                    return "ptt-start";
                case "--ptt-stop":
                    return "ptt-stop";
                case "--settings":
                    return "settings";
                case "--workspace" when i + 1 < args.Length:
                    return $"workspace:{args[i + 1]}";
            }
        }

        return "show-hud";
    }

    public bool TryAcquirePrimary()
    {
        if (OperatingSystem.IsWindows())
        {
            _windowsMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                _windowsMutex.Dispose();
                _windowsMutex = null;
                return false;
            }

            return true;
        }

        try
        {
            var dir = Path.GetDirectoryName(LinuxLockFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _linuxLockFile = new FileStream(
                LinuxLockFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to acquire Linux single-instance lock", ex);
            return true;
        }
    }

    public void StartListening()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        if (OperatingSystem.IsWindows())
        {
            _ = Task.Run(() => RunWindowsPipeServerAsync(ct), ct);
        }
        else
        {
            _ = Task.Run(() => RunUnixSocketServerAsync(ct), ct);
        }
    }

    public static bool TrySendCommandToExistingInstance(string command)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var client = new NamedPipeClientStream(".", WindowsPipeName, PipeDirection.Out);
                client.Connect(1200);
                using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                writer.WriteLine(command);
                return true;
            }

            var sockPath = LinuxSocketPath;
            if (!File.Exists(sockPath))
            {
                return false;
            }

            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(sockPath));
            var bytes = Encoding.UTF8.GetBytes(command + "\n");
            socket.Send(bytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task RunWindowsPipeServerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    WindowsPipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    CommandReceived?.Invoke(line.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.Error("Windows IPC pipe error", ex);
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task RunUnixSocketServerAsync(CancellationToken ct)
    {
        var sockPath = LinuxSocketPath;
        try
        {
            if (File.Exists(sockPath))
            {
                File.Delete(sockPath);
            }

            _unixListener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _unixListener.Bind(new UnixDomainSocketEndPoint(sockPath));
            _unixListener.Listen(8);

            while (!ct.IsCancellationRequested)
            {
                using var client = await _unixListener.AcceptAsync(ct).ConfigureAwait(false);
                using var stream = new NetworkStream(client, ownsSocket: false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    CommandReceived?.Invoke(line.Trim());
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
        catch (SocketException) when (ct.IsCancellationRequested)
        {
            // Listener closed during shutdown.
        }
        catch (Exception ex)
        {
            Logger.Error("Unix IPC socket error", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        try { _unixListener?.Dispose(); } catch { /* ignore */ }
        _unixListener = null;

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                if (File.Exists(LinuxSocketPath))
                {
                    File.Delete(LinuxSocketPath);
                }
            }
            catch { /* ignore */ }

            try { _linuxLockFile?.Dispose(); } catch { /* ignore */ }
            _linuxLockFile = null;
        }
        else if (_windowsMutex is not null)
        {
            try { _windowsMutex.ReleaseMutex(); } catch { /* ignore */ }
            _windowsMutex.Dispose();
            _windowsMutex = null;
        }
    }
}
