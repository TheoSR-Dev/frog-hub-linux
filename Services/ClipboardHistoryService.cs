using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using FrogHub.Models;
using WpfClipboard = System.Windows.Clipboard;

namespace FrogHub.Services;

/// <summary>
/// Persistent clipboard history vault (pins, deduplication, 20 unpinned slots) +
/// Win32 WM_CLIPBOARDUPDATE listener for non-intrusive ambient toasts.
/// </summary>
public sealed class ClipboardHistoryService : IDisposable
{
    private readonly object _sync = new();
    private readonly string _historyPath;
    private readonly int _maxUnpinned;
    private List<ClipboardEntry> _entries = [];

    private HwndSource? _hwndSource;
    private IntPtr _hwnd = IntPtr.Zero;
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
        if (_hwndSource is not null)
        {
            return;
        }

        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        if (!NativeMethods.AddClipboardFormatListener(_hwnd))
        {
            Logger.Error("AddClipboardFormatListener failed for FrogHudWindow.");
        }
    }

    public void SuppressNext(string text)
    {
        lock (_sync)
        {
            _suppressedText = text;
            _suppressedUntilUtc = DateTime.UtcNow.AddSeconds(2);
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

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            try
            {
                if (WpfClipboard.ContainsText())
                {
                    var text = WpfClipboard.GetText();
                    RecordClipboardText(text, suppressToast: false);
                }
            }
            catch
            {
                // Clipboard can be momentarily locked by another process.
            }
        }

        return IntPtr.Zero;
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
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.RemoveClipboardFormatListener(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
