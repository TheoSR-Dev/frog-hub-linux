using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace FrogHub.Services;

/// <summary>
/// Cross-platform 16kHz 16-bit mono WAV microphone recorder:
/// - Windows: NAudio WaveInEvent.
/// - Linux: PipeWire (pw-record) -> PulseAudio (parec) -> ALSA (arecord).
/// </summary>
public sealed class AudioCaptureService : IDisposable
{
    private readonly object _sync = new();

    // Windows NAudio state
    private WaveInEvent? _waveIn;
    private WaveFileWriter? _writer;

    // Linux external recorder state
    private Process? _linuxRecorder;
    private CancellationTokenSource? _linuxReadCts;
    private Task? _linuxReadTask;

    private MemoryStream? _pcmBuffer;
    private bool _recording;

    public event Action<double>? AmplitudeChanged;

    public bool IsRecording
    {
        get
        {
            lock (_sync)
            {
                return _recording;
            }
        }
    }

    public bool StartRecording()
    {
        if (OperatingSystem.IsWindows())
        {
            return StartRecordingWindows();
        }

        if (OperatingSystem.IsLinux())
        {
            return StartRecordingLinux();
        }

        return false;
    }

    public byte[]? StopRecording()
    {
        if (OperatingSystem.IsWindows())
        {
            return StopRecordingWindows();
        }

        if (OperatingSystem.IsLinux())
        {
            return StopRecordingLinux();
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private bool StartRecordingWindows()
    {
        lock (_sync)
        {
            if (_recording)
            {
                return true;
            }

            try
            {
                if (WaveInEvent.DeviceCount <= 0)
                {
                    Logger.Error("No audio input device found.");
                    return false;
                }

                var format = new WaveFormat(16000, 16, 1);
                _pcmBuffer = new MemoryStream();
                _writer = new WaveFileWriter(new IgnoreDisposeStream(_pcmBuffer), format);
                _waveIn = new WaveInEvent
                {
                    WaveFormat = format,
                    BufferMilliseconds = 40
                };
                _waveIn.DataAvailable += OnWindowsDataAvailable;
                _waveIn.StartRecording();
                _recording = true;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to start Windows audio capture", ex);
                CleanupLocked();
                return false;
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private byte[]? StopRecordingWindows()
    {
        lock (_sync)
        {
            if (!_recording)
            {
                return null;
            }

            _recording = false;
            try
            {
                _waveIn?.StopRecording();
                _writer?.Flush();
                var wavBytes = _pcmBuffer?.ToArray();
                return wavBytes is { Length: > 44 } ? wavBytes : null;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to stop Windows audio capture", ex);
                return null;
            }
            finally
            {
                CleanupLocked();
                AmplitudeChanged?.Invoke(0);
            }
        }
    }

    private bool StartRecordingLinux()
    {
        lock (_sync)
        {
            if (_recording)
            {
                return true;
            }

            try
            {
                var (exe, args) = ResolveLinuxRecorder();
                if (string.IsNullOrWhiteSpace(exe))
                {
                    Logger.Error("No Linux audio recorder found (pw-record / parec / arecord).");
                    return false;
                }

                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (var arg in args)
                {
                    psi.ArgumentList.Add(arg);
                }

                var proc = Process.Start(psi);
                if (proc is null)
                {
                    return false;
                }

                _pcmBuffer = new MemoryStream();
                _linuxRecorder = proc;
                _linuxReadCts = new CancellationTokenSource();
                _recording = true;
                var ct = _linuxReadCts.Token;

                _linuxReadTask = Task.Run(() => ReadLinuxPcmLoop(proc, ct), ct);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to start Linux audio capture", ex);
                CleanupLocked();
                return false;
            }
        }
    }

    private byte[]? StopRecordingLinux()
    {
        Process? proc;
        Task? readTask;
        CancellationTokenSource? cts;

        lock (_sync)
        {
            if (!_recording)
            {
                return null;
            }

            _recording = false;
            proc = _linuxRecorder;
            readTask = _linuxReadTask;
            cts = _linuxReadCts;
        }

        try
        {
            cts?.Cancel();
            if (proc is not null && !proc.HasExited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                try { proc.WaitForExit(1000); } catch { /* ignore */ }
            }

            if (readTask is not null)
            {
                try { readTask.Wait(1000); } catch { /* ignore */ }
            }

            lock (_sync)
            {
                var pcmBytes = _pcmBuffer?.ToArray();
                if (pcmBytes is null || pcmBytes.Length < 1600)
                {
                    return null;
                }

                return WrapPcmAsWav16kMono(pcmBytes);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to stop Linux audio capture", ex);
            return null;
        }
        finally
        {
            lock (_sync)
            {
                CleanupLocked();
            }

            AmplitudeChanged?.Invoke(0);
        }
    }

    private void ReadLinuxPcmLoop(Process proc, CancellationToken ct)
    {
        var buffer = new byte[1280]; // 40ms at 16kHz 16-bit mono
        try
        {
            var stream = proc.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }

                lock (_sync)
                {
                    if (!_recording || _pcmBuffer is null)
                    {
                        break;
                    }

                    _pcmBuffer.Write(buffer, 0, read);
                }

                PublishAmplitude(buffer, read);
            }
        }
        catch
        {
            // Stream closed on StopRecording.
        }
    }

    private static (string? Exe, string[] Args) ResolveLinuxRecorder()
    {
        var pwRecord = PlatformProcess.FindExecutable("pw-record");
        if (!string.IsNullOrWhiteSpace(pwRecord))
        {
            return (pwRecord, ["--format=s16", "--rate=16000", "--channels=1", "--raw", "-"]);
        }

        var parec = PlatformProcess.FindExecutable("parec");
        if (!string.IsNullOrWhiteSpace(parec))
        {
            return (parec, ["--format=s16le", "--rate=16000", "--channels=1", "--raw"]);
        }

        var arecord = PlatformProcess.FindExecutable("arecord");
        if (!string.IsNullOrWhiteSpace(arecord))
        {
            return (arecord, ["-q", "-f", "S16_LE", "-r", "16000", "-c", "1", "-t", "raw", "-"]);
        }

        return (null, []);
    }

    internal static byte[] WrapPcmAsWav16kMono(byte[] pcmBytes)
    {
        const int sampleRate = 16000;
        const short bitsPerSample = 16;
        const short channels = 1;
        var byteRate = sampleRate * channels * (bitsPerSample / 8);
        var blockAlign = (short)(channels * (bitsPerSample / 8));

        using var ms = new MemoryStream(44 + pcmBytes.Length);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write("RIFF"u8);
        bw.Write(36 + pcmBytes.Length);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write(blockAlign);
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(pcmBytes.Length);
        bw.Write(pcmBytes);
        bw.Flush();
        return ms.ToArray();
    }

    private void OnWindowsDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_sync)
        {
            if (!_recording || _writer is null)
            {
                return;
            }

            _writer.Write(e.Buffer, 0, e.BytesRecorded);
        }

        PublishAmplitude(e.Buffer, e.BytesRecorded);
    }

    private void PublishAmplitude(byte[] buffer, int bytesRecorded)
    {
        if (bytesRecorded < 2)
        {
            return;
        }

        double sumSq = 0;
        var sampleCount = bytesRecorded / 2;
        for (var i = 0; i < bytesRecorded - 1; i += 2)
        {
            var sample = BitConverter.ToInt16(buffer, i) / 32768.0;
            sumSq += sample * sample;
        }

        var rms = Math.Sqrt(sumSq / sampleCount);
        var normalized = Math.Clamp(rms * 5.5, 0.0, 1.0);
        AmplitudeChanged?.Invoke(normalized);
    }

    private void CleanupLocked()
    {
        if (_waveIn is not null)
        {
            _waveIn.DataAvailable -= OnWindowsDataAvailable;
            _waveIn.Dispose();
            _waveIn = null;
        }

        _writer?.Dispose();
        _writer = null;

        if (_linuxRecorder is not null)
        {
            try
            {
                if (!_linuxRecorder.HasExited)
                {
                    _linuxRecorder.Kill(entireProcessTree: true);
                }
            }
            catch { /* ignore */ }
            _linuxRecorder.Dispose();
            _linuxRecorder = null;
        }

        _linuxReadCts?.Dispose();
        _linuxReadCts = null;
        _linuxReadTask = null;

        _pcmBuffer?.Dispose();
        _pcmBuffer = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _recording = false;
            CleanupLocked();
        }
    }

    private sealed class IgnoreDisposeStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { }
    }
}
