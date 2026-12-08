using System;
using System.IO;
using NAudio.Wave;

namespace FrogHub.Services;

public sealed class AudioCaptureService : IDisposable
{
    private readonly object _sync = new();
    private WaveInEvent? _waveIn;
    private MemoryStream? _pcmBuffer;
    private WaveFileWriter? _writer;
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
                _waveIn.DataAvailable += OnDataAvailable;
                _waveIn.StartRecording();
                _recording = true;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("Failed to start audio capture", ex);
                CleanupLocked();
                return false;
            }
        }
    }

    public byte[]? StopRecording()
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
                Logger.Error("Failed to stop audio capture", ex);
                return null;
            }
            finally
            {
                CleanupLocked();
                AmplitudeChanged?.Invoke(0);
            }
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_sync)
        {
            if (!_recording || _writer is null)
            {
                return;
            }

            _writer.Write(e.Buffer, 0, e.BytesRecorded);
        }

        if (e.BytesRecorded < 2)
        {
            return;
        }

        double sumSq = 0;
        var sampleCount = e.BytesRecorded / 2;
        for (var i = 0; i < e.BytesRecorded - 1; i += 2)
        {
            var sample = BitConverter.ToInt16(e.Buffer, i) / 32768.0;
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
            _waveIn.DataAvailable -= OnDataAvailable;
            _waveIn.Dispose();
            _waveIn = null;
        }

        _writer?.Dispose();
        _writer = null;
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
