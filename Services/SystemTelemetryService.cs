using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Lightweight Win32 CPU/RAM/Battery telemetry sampler active only while HUD is displayed.
/// </summary>
public sealed class SystemTelemetryService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrevTimes;

    public event Action<SystemTelemetrySnapshot>? TelemetryUpdated;

    public SystemTelemetrySnapshot Latest { get; private set; } = new(0, 0, 0, 0, false, 0, false);

    public SystemTelemetryService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1.5)
        };
        _timer.Tick += (_, _) => SampleAndPublish();
    }

    public void Start()
    {
        SampleAndPublish();
        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    public void Stop()
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
        }
    }

    public void SampleAndPublish()
    {
        var snapshot = CaptureSnapshot();
        Latest = snapshot;
        TelemetryUpdated?.Invoke(snapshot);
    }

    private SystemTelemetrySnapshot CaptureSnapshot()
    {
        double cpuPct = Latest.CpuPercent;
        if (NativeMethods.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            var idle = idleFt.ToUInt64();
            var kernel = kernelFt.ToUInt64();
            var user = userFt.ToUInt64();

            if (_hasPrevTimes)
            {
                var idleDiff = idle >= _prevIdle ? idle - _prevIdle : 0;
                var kernelDiff = kernel >= _prevKernel ? kernel - _prevKernel : 0;
                var userDiff = user >= _prevUser ? user - _prevUser : 0;
                var total = kernelDiff + userDiff;
                if (total > 0)
                {
                    var active = total > idleDiff ? total - idleDiff : 0;
                    cpuPct = Math.Clamp((active * 100.0) / total, 0.0, 100.0);
                }
            }

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasPrevTimes = true;
        }

        double ramPct = 0, ramUsedGb = 0, ramTotalGb = 0;
        var mem = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        if (NativeMethods.GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            ramTotalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            var usedBytes = mem.ullTotalPhys - mem.ullAvailPhys;
            ramUsedGb = usedBytes / (1024.0 * 1024.0 * 1024.0);
            ramPct = Math.Clamp((usedBytes * 100.0) / mem.ullTotalPhys, 0.0, 100.0);
        }

        bool hasBattery = false;
        int batteryPct = 100;
        bool isCharging = false;
        if (NativeMethods.GetSystemPowerStatus(out var pwr))
        {
            // BatteryFlag == 128 means no system battery; 255 unknown.
            if (pwr.BatteryFlag != 128 && pwr.BatteryFlag != 255 && pwr.BatteryLifePercent <= 100)
            {
                hasBattery = true;
                batteryPct = pwr.BatteryLifePercent;
                isCharging = pwr.ACLineStatus == 1;
            }
        }

        return new SystemTelemetrySnapshot(
            Math.Round(cpuPct, 1),
            Math.Round(ramPct, 1),
            Math.Round(ramUsedGb, 1),
            Math.Round(ramTotalGb, 1),
            hasBattery,
            batteryPct,
            isCharging);
    }

    public void Dispose() => Stop();
}
