using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Persistent clipboard history vault (pins, deduplication, 20 unpinned slots) +
/// cross-platform clipboard listener:
/// - Windows: Win32 WM_CLIPBOARDUPDATE via Avalonia WndProc hook.
/// - Linux: wl-paste (Wayland) / xclip / xsel lightweight watcher.
/// </summary>
public sealed class ClipboardHistoryService : IDisposable
{
    private readonly object _sync = new();
    private readonly string _historyPath;
    private readonly int _maxUnpinned;
    private List<ClipboardEntry> _entries = [];

    private TopLevel? _topLevel;
    private IntPtr _hwnd = IntPtr.Zero;
    private Win32Properties.CustomWndProcHookCallback? _wndProcCallback;
    private CancellationTokenSource? _linuxPollCts;

    private string? _suppressedText;
    private DateTime _suppressedUntilUtc = DateTime.MinValue;
    private string _lastCaptured = string.Empty;
    private DateTime _lastCapturedUtc = DateTime.MinValue;

    public event Action<ClipboardEntry>? NewTextCopied;
    public event Action? HistoryChanged;

    public ClipboardHistoryService(string? historyPath = null, int maxUnpinned = 20)
    {
        _historyPath = string.IsNullOrWhiteSpace(historyPath) ? ConfigService.ClipboardHistoryFilePath : historyPath;
        _maxUnpinned = Math.Clamp(maxUnpinned, 5, 100);
        Load();
    }

    public IReadOnlyList<ClipboardEntry> GetEntries()
    {
        lock (_sync)
        {
            return _entries
                .OrderByDescending(e => e.IsPinned)
                .ThenByDescending(e => e.TimestampUtc)
                .ToList();
        }
    }

    public void StartListening(Window window)
    {
        _topLevel = TopLevel.GetTopLevel(window) ?? window;

        if (OperatingSystem.IsWindows())
        {
            StartListeningWindows(window);
        }
        else if (OperatingSystem.IsLinux())
        {
            StartListeningLinux();
        }
    }

    private void StartListeningWindows(Window window)
    {
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || _hwnd != IntPtr.Zero)
        {
            return;
        }

        _hwnd = handle;
        _wndProcCallback = OnWindowsWndProc;
        Win32Properties.AddWndProcHookCallback(window, _wndProcCallback);
        if (!NativeMethods.AddClipboardFormatListener(_hwnd))
        {
            Logger.Error("AddClipboardFormatListener failed for FrogHudWindow.");
        }
    }

    private IntPtr OnWindowsWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            _ = ReadAvaloniaClipboardAsync();
        }

        return IntPtr.Zero;
    }

    private async Task ReadAvaloniaClipboardAsync()
    {
        try
        {
            var clipboard = _topLevel?.Clipboard;
            if (clipboard is null)
            {
                return;
            }

            var text = await clipboard.GetTextAsync();
            if (!string.IsNullOrWhiteSpace(text))
            {
                RecordClipboardText(text, suppressToast: false);
            }
        }
        catch
        {
            // Clipboard can be momentarily locked by another process.
        }
    }

    private void StartListeningLinux()
    {
        if (_linuxPollCts is not null)
        {
            return;
        }

        _linuxPollCts = new CancellationTokenSource();
        var ct = _linuxPollCts.Token;

        _ = Task.Run(async () =>
        {
            // Seed with current clipboard so startup does not fire a toast for old clipboard text.
            var initial = TryReadLinuxClipboardText();
            if (!string.IsNullOrWhiteSpace(initial))
            {
                lock (_sync)
                {
                    _lastCaptured = initial.Trim();
                    _lastCapturedUtc = DateTime.UtcNow;
                }
            }

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(900, ct).ConfigureAwait(false);
                    var current = TryReadLinuxClipboardText();
                    if (string.IsNullOrWhiteSpace(current))
                    {
                        continue;
                    }

                    var trimmed = current.Trim();
                    var changed = false;
                    lock (_sync)
                    {
                        changed = !string.Equals(_lastCaptured, trimmed, StringComparison.Ordinal);
                    }

                    if (changed)
                    {
                        RecordClipboardText(trimmed, suppressToast: false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Ignore transient clipboard read errors.
                }
            }
        }, ct);
    }

    public static string? TryReadLinuxClipboardText()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        if (PlatformProcess.IsWaylandSession)
        {
            var wlPaste = PlatformProcess.FindExecutable("wl-paste");
            if (!string.IsNullOrWhiteSpace(wlPaste))
            {
                var (code, stdout, _) = PlatformProcess.RunCommand(wlPaste, ["--no-newline", "--type", "text/plain"], timeoutMs: 800);
                if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
                {
                    return stdout;
                }
            }
        }

        var xclip = PlatformProcess.FindExecutable("xclip");
        if (!string.IsNullOrWhiteSpace(xclip))
        {
            var (code, stdout, _) = PlatformProcess.RunCommand(xclip, ["-o", "-selection", "clipboard"], timeoutMs: 800);
            if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                return stdout;
            }
        }

        var xsel = PlatformProcess.FindExecutable("xsel");
        if (!string.IsNullOrWhiteSpace(xsel))
        {
            var (code, stdout, _) = PlatformProcess.RunCommand(xsel, ["-ob"], timeoutMs: 800);
            if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                return stdout;
            }
        }

        return null;
    }

    public void SetSystemClipboardText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        SuppressNext(text);

        if (OperatingSystem.IsLinux())
        {
            if (TryWriteLinuxClipboardText(text))
            {
                return;
            }
        }

        var clipboard = _topLevel?.Clipboard;
        if (clipboard is not null)
        {
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await clipboard.SetTextAsync(text);
                }
                catch (Exception ex)
                {
                    Logger.Error("Avalonia SetTextAsync failed", ex);
                }
            });
        }
    }

    private static bool TryWriteLinuxClipboardText(string text)
    {
        try
        {
            if (PlatformProcess.IsWaylandSession)
            {
                var wlCopy = PlatformProcess.FindExecutable("wl-copy");
                if (!string.IsNullOrWhiteSpace(wlCopy))
                {
                    var psi = new ProcessStartInfo(wlCopy)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true
                    };
                    var proc = Process.Start(psi);
                    if (proc is not null)
                    {
                        proc.StandardInput.Write(text);
                        proc.StandardInput.Close();
                        // Do not kill wl-copy; on Wayland wl-copy stays resident to serve paste requests.
                        return true;
                    }
                }
            }

            var xclip = PlatformProcess.FindExecutable("xclip");
            if (!string.IsNullOrWhiteSpace(xclip))
            {
                var (code, _, _) = PlatformProcess.RunCommand(xclip, ["-selection", "clipboard"], timeoutMs: 1500, stdinText: text);
                if (code == 0)
                {
                    return true;
                }
            }

            var xsel = PlatformProcess.FindExecutable("xsel");
            if (!string.IsNullOrWhiteSpace(xsel))
            {
                var (code, _, _) = PlatformProcess.RunCommand(xsel, ["-ib"], timeoutMs: 1500, stdinText: text);
                if (code == 0)
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("TryWriteLinuxClipboardText failed", ex);
        }

        return false;
    }

    public void SuppressNext(string text)
    {
        lock (_sync)
        {
            _suppressedText = text.Trim();
            _suppressedUntilUtc = DateTime.UtcNow.AddSeconds(3);
            _lastCaptured = _suppressedText;
            _lastCapturedUtc = DateTime.UtcNow;
        }
    }

    public ClipboardEntry? RecordClipboardText(string? rawText, bool suppressToast = false)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return null;
        }

        var trimmed = rawText.Trim();
        if (trimmed.Length < 2)
        {
            return null;
        }

        ClipboardEntry created;
        bool shouldToast;
        lock (_sync)
        {
            if (_suppressedText is not null &&
                DateTime.UtcNow <= _suppressedUntilUtc &&
                string.Equals(_suppressedText, trimmed, StringComparison.Ordinal))
            {
                _suppressedText = null;
                return null;
            }

            if (string.Equals(_lastCaptured, trimmed, StringComparison.Ordinal) &&
                (DateTime.UtcNow - _lastCapturedUtc).TotalSeconds < 2)
            {
                return null;
            }

            _lastCaptured = trimmed;
            _lastCapturedUtc = DateTime.UtcNow;

            var existing = _entries.FirstOrDefault(e => string.Equals(e.Text, trimmed, StringComparison.Ordinal));
            var preservedPin = existing?.IsPinned ?? false;
            if (existing is not null)
            {
                _entries.Remove(existing);
            }

            created = new ClipboardEntry
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                Text = trimmed,
                TimestampUtc = DateTimeOffset.UtcNow,
                IsPinned = preservedPin
            };
            _entries.Insert(0, created);
            TrimUnpinnedLocked();
            SaveLocked();
            shouldToast = !suppressToast;
        }

        HistoryChanged?.Invoke();
        if (shouldToast)
        {
            NewTextCopied?.Invoke(created);
        }

        return created;
    }

    public void TogglePin(string id)
    {
        lock (_sync)
        {
            var entry = _entries.FirstOrDefault(e => e.Id == id);
            if (entry is null)
            {
                return;
            }

            entry.IsPinned = !entry.IsPinned;
            TrimUnpinnedLocked();
            SaveLocked();
        }

        HistoryChanged?.Invoke();
    }

    public void Delete(string id)
    {
        lock (_sync)
        {
            if (_entries.RemoveAll(e => e.Id == id) > 0)
            {
                SaveLocked();
            }
        }

        HistoryChanged?.Invoke();
    }

    public void ClearUnpinned()
    {
        lock (_sync)
        {
            _entries.RemoveAll(e => !e.IsPinned);
            SaveLocked();
        }

        HistoryChanged?.Invoke();
    }

    private void TrimUnpinnedLocked()
    {
        var unpinned = _entries.Where(e => !e.IsPinned)
            .OrderByDescending(e => e.TimestampUtc)
            .Skip(_maxUnpinned)
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (unpinned.Count > 0)
        {
            _entries.RemoveAll(e => unpinned.Contains(e.Id));
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_historyPath))
            {
                return;
            }

            var raw = File.ReadAllText(_historyPath);
            var loaded = JsonSerializer.Deserialize<List<ClipboardEntry>>(raw);
            if (loaded is not null)
            {
                _entries = loaded;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to load clipboard history", ex);
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_historyPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_historyPath, json);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to save clipboard history", ex);
        }
    }

    public void Dispose()
    {
        _linuxPollCts?.Cancel();
        _linuxPollCts?.Dispose();
        _linuxPollCts = null;

        if (_topLevel is Window win && _wndProcCallback is not null)
        {
            Win32Properties.RemoveWndProcHookCallback(win, _wndProcCallback);
            _wndProcCallback = null;
        }

        if (OperatingSystem.IsWindows() && _hwnd != IntPtr.Zero)
        {
            NativeMethods.RemoveClipboardFormatListener(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
