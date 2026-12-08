using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Manages countdown timers + an integrated Pomodoro arc state for the F.R.O.G. HUD.
/// </summary>
public sealed class TimerService : IDisposable
{
    private readonly ConcurrentDictionary<Guid, (TimerEntry Entry, System.Threading.Timer Handle)> _timers = new();
    private readonly object _pomoSync = new();

    private Guid? _activePomodoroId;
    private int _pomoTotalSeconds;
    private int _pomoRemainingSeconds;
    private string _pomoLabel = "Pomodoro";
    private bool _pomoRunning;
    private bool _pomoPaused;

    public event Action<TimerEntry>? TimerElapsed;
    public event Action? StateChanged;

    public TimerEntry Schedule(int seconds, string label, bool isPomodoro = false)
    {
        var clamped = Math.Clamp(seconds, 1, 86400);
        var id = Guid.NewGuid();
        var cleanLabel = string.IsNullOrWhiteSpace(label) ? (isPomodoro ? "Pomodoro" : "Minuteur") : label.Trim();
        var entry = new TimerEntry(id, cleanLabel, DateTimeOffset.Now.AddSeconds(clamped), clamped, isPomodoro);

        var timer = new System.Threading.Timer(_ =>
        {
            if (_timers.TryRemove(id, out var removed))
            {
                removed.Handle.Dispose();
                lock (_pomoSync)
                {
                    if (_activePomodoroId == id)
                    {
                        _activePomodoroId = null;
                        _pomoRunning = false;
                        _pomoPaused = false;
                        _pomoRemainingSeconds = 0;
                    }
                }

                TimerElapsed?.Invoke(removed.Entry);
                StateChanged?.Invoke();
            }
        }, null, TimeSpan.FromSeconds(clamped), Timeout.InfiniteTimeSpan);

        _timers[id] = (entry, timer);
        StateChanged?.Invoke();
        return entry;
    }

    public TimerEntry StartPomodoro(int minutes = 25, string? label = null)
    {
        StopPomodoro();
        var clampedMin = Math.Clamp(minutes, 1, 180);
        var secs = clampedMin * 60;
        var cleanLabel = string.IsNullOrWhiteSpace(label) ? $"Focus {clampedMin}m" : label.Trim();
        var entry = Schedule(secs, cleanLabel, isPomodoro: true);

        lock (_pomoSync)
        {
            _activePomodoroId = entry.Id;
            _pomoTotalSeconds = secs;
            _pomoRemainingSeconds = secs;
            _pomoLabel = cleanLabel;
            _pomoRunning = true;
            _pomoPaused = false;
        }

        StateChanged?.Invoke();
        return entry;
    }

    public void TogglePausePomodoro()
    {
        lock (_pomoSync)
        {
            if (!_pomoRunning)
            {
                return;
            }

            if (!_pomoPaused)
            {
                if (_activePomodoroId is { } id && _timers.TryRemove(id, out var existing))
                {
                    var rem = (int)Math.Max(1, Math.Ceiling((existing.Entry.DueAt - DateTimeOffset.Now).TotalSeconds));
                    _pomoRemainingSeconds = rem;
                    existing.Handle.Dispose();
                }

                _pomoPaused = true;
            }
            else
            {
                var resumed = Schedule(Math.Max(1, _pomoRemainingSeconds), _pomoLabel, isPomodoro: true);
                _activePomodoroId = resumed.Id;
                _pomoPaused = false;
            }
        }

        StateChanged?.Invoke();
    }

    public void StopPomodoro()
    {
        lock (_pomoSync)
        {
            if (_activePomodoroId is { } id && _timers.TryRemove(id, out var existing))
            {
                existing.Handle.Dispose();
            }

            _activePomodoroId = null;
            _pomoRunning = false;
            _pomoPaused = false;
            _pomoTotalSeconds = 0;
            _pomoRemainingSeconds = 0;
        }

        StateChanged?.Invoke();
    }

    public (bool Active, bool Paused, int RemainingSeconds, int TotalSeconds, string Label) GetPomodoroStatus()
    {
        lock (_pomoSync)
        {
            if (!_pomoRunning)
            {
                return (false, false, 0, 0, "Prêt");
            }

            if (_pomoPaused)
            {
                return (true, true, _pomoRemainingSeconds, Math.Max(1, _pomoTotalSeconds), _pomoLabel);
            }

            if (_activePomodoroId is { } id && _timers.TryGetValue(id, out var active))
            {
                var rem = (int)Math.Max(0, Math.Ceiling((active.Entry.DueAt - DateTimeOffset.Now).TotalSeconds));
                return (true, false, rem, Math.Max(1, _pomoTotalSeconds), _pomoLabel);
            }

            return (false, false, 0, 0, "Prêt");
        }
    }

    public IReadOnlyList<TimerEntry> GetActive() =>
        _timers.Values.Select(v => v.Entry).OrderBy(e => e.DueAt).ToList();

    public void Dispose()
    {
        foreach (var kv in _timers)
        {
            kv.Value.Handle.Dispose();
        }

        _timers.Clear();
    }
}
