using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Threading;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Lightweight cross-platform CPU/RAM/Battery telemetry sampler active only while HUD is displayed.
/// - Windows: Win32 GetSystemTimes, GlobalMemoryStatusEx, GetSystemPowerStatus.
/// - Linux: /proc/stat, /proc/meminfo, /sys/class/power_supply.
/// </summary>
public sealed class SystemTelemetryService : IDisposable
{
    private readonly DispatcherTimer? _uiTimer;
    private ulong _prevIdle;
    private ulong _prevTotalOrKernel;
    private ulong _prevUser;
    private bool _hasPrevTimes;

    public event Action<SystemTelemetrySnapshot>? TelemetryUpdated;

    public SystemTelemetrySnapshot Latest { get; private set; } = new(0, 0, 0, 0, false, 0, false);

    public SystemTelemetryService(bool useUiTimer = true)
    {
        if (useUiTimer)
        {
            _uiTimer = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => SampleAndPublish());
        }
    }

    public void Start()
    {
        SampleAndPublish();
        if (_uiTimer is not null && !_uiTimer.IsEnabled)
        {
            _uiTimer.Start();
        }
    }

    public void Stop()
    {
        if (_uiTimer is not null && _uiTimer.IsEnabled)
        {
            _uiTimer.Stop();
        }
    }

    public void SampleAndPublish()
    {
        var snapshot = CaptureSnapshot();
        Latest = snapshot;
        TelemetryUpdated?.Invoke(snapshot);
    }

    public SystemTelemetrySnapshot CaptureSnapshot()
    {
        if (OperatingSystem.IsWindows())
        {
            return CaptureWindowsSnapshot();
        }

        if (OperatingSystem.IsLinux())
        {
            return CaptureLinuxSnapshot();
        }

        return Latest;
    }

    private SystemTelemetrySnapshot CaptureWindowsSnapshot()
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
                var kernelDiff = kernel >= _prevTotalOrKernel ? kernel - _prevTotalOrKernel : 0;
                var userDiff = user >= _prevUser ? user - _prevUser : 0;
                var total = kernelDiff + userDiff;
                if (total > 0)
                {
                    var active = total > idleDiff ? total - idleDiff : 0;
                    cpuPct = Math.Clamp((active * 100.0) / total, 0.0, 100.0);
                }
            }

            _prevIdle = idle;
            _prevTotalOrKernel = kernel;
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

    private SystemTelemetrySnapshot CaptureLinuxSnapshot()
    {
        double cpuPct = Latest.CpuPercent;
        try
        {
            if (File.Exists("/proc/stat"))
            {
                var firstLine = File.ReadLines("/proc/stat").FirstOrDefault();
                if (TryParseLinuxCpuLine(firstLine, out var idle, out var total))
                {
                    if (_hasPrevTimes && total > _prevTotalOrKernel)
                    {
                        var totalDiff = total - _prevTotalOrKernel;
                        var idleDiff = idle >= _prevIdle ? idle - _prevIdle : 0;
                        var active = totalDiff > idleDiff ? totalDiff - idleDiff : 0;
                        cpuPct = Math.Clamp((active * 100.0) / totalDiff, 0.0, 100.0);
                    }

                    _prevIdle = idle;
                    _prevTotalOrKernel = total;
                    _hasPrevTimes = true;
                }
            }
        }
        catch
        {
            // Keep previous value on transient read issues.
        }

        double ramPct = 0, ramUsedGb = 0, ramTotalGb = 0;
        try
        {
            if (File.Exists("/proc/meminfo"))
            {
                (ramPct, ramUsedGb, ramTotalGb) = ParseLinuxMemInfo(File.ReadLines("/proc/meminfo"));
            }
        }
        catch
        {
            // Ignore.
        }

        var (hasBattery, batteryPct, isCharging) = ReadLinuxBattery();

        return new SystemTelemetrySnapshot(
            Math.Round(cpuPct, 1),
            Math.Round(ramPct, 1),
            Math.Round(ramUsedGb, 1),
            Math.Round(ramTotalGb, 1),
            hasBattery,
            batteryPct,
            isCharging);
    }

    internal static bool TryParseLinuxCpuLine(string? line, out ulong idleTotal, out ulong grandTotal)
    {
        idleTotal = 0;
        grandTotal = 0;
        if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("cpu ", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5)
        {
            return false;
        }

        ulong sum = 0;
        ulong idle = 0;
        ulong iowait = 0;
        for (var i = 1; i < parts.Length; i++)
        {
            if (!ulong.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
            {
                continue;
            }

            sum += val;
            if (i == 4) idle = val;
            else if (i == 5) iowait = val;
        }

        if (sum == 0)
        {
            return false;
        }

        idleTotal = idle + iowait;
        grandTotal = sum;
        return true;
    }

    internal static (double RamPct, double RamUsedGb, double RamTotalGb) ParseLinuxMemInfo(System.Collections.Generic.IEnumerable<string> lines)
    {
        ulong totalKb = 0;
        ulong availKb = 0;
        ulong freeKb = 0;

        foreach (var line in lines)
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
            {
                totalKb = ExtractFirstUlong(line);
            }
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
            {
                availKb = ExtractFirstUlong(line);
            }
            else if (line.StartsWith("MemFree:", StringComparison.Ordinal))
            {
                freeKb = ExtractFirstUlong(line);
            }
        }

        if (totalKb == 0)
        {
            return (0, 0, 0);
        }

        var effectiveAvailKb = availKb > 0 ? availKb : freeKb;
        var usedKb = totalKb > effectiveAvailKb ? totalKb - effectiveAvailKb : 0;
        var totalGb = totalKb / (1024.0 * 1024.0);
        var usedGb = usedKb / (1024.0 * 1024.0);
        var pct = Math.Clamp((usedKb * 100.0) / totalKb, 0.0, 100.0);
        return (pct, usedGb, totalGb);
    }

    private static ulong ExtractFirstUlong(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts.Skip(1))
        {
            if (ulong.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            {
                return v;
            }
        }

        return 0;
    }

    private static (bool HasBattery, int BatteryPct, bool IsCharging) ReadLinuxBattery()
    {
        try
        {
            const string powerRoot = "/sys/class/power_supply";
            if (!Directory.Exists(powerRoot))
            {
                return (false, 100, false);
            }

            foreach (var dir in Directory.EnumerateDirectories(powerRoot))
            {
                var typePath = Path.Combine(dir, "type");
                var capPath = Path.Combine(dir, "capacity");
                if (!File.Exists(typePath) || !File.Exists(capPath))
                {
                    continue;
                }

                var type = File.ReadAllText(typePath).Trim();
                if (!string.Equals(type, "Battery", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var capRaw = File.ReadAllText(capPath).Trim();
                if (!int.TryParse(capRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
                {
                    continue;
                }

                var statusPath = Path.Combine(dir, "status");
                var status = File.Exists(statusPath) ? File.ReadAllText(statusPath).Trim() : string.Empty;
                var charging = status.Equals("Charging", StringComparison.OrdinalIgnoreCase) ||
                               status.Equals("Full", StringComparison.OrdinalIgnoreCase);

                return (true, Math.Clamp(pct, 0, 100), charging);
            }
        }
        catch
        {
            // Ignore sysfs errors.
        }

        return (false, 100, false);
    }

    public void Dispose() => Stop();
}
