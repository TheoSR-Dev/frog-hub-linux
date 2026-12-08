using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// Cross-platform TTS engine:
/// - Piper local neural TTS on Windows and Linux (when executable + ONNX model are available).
/// - Fallback: Windows SAPI on Windows; espeak-ng / spd-say on Linux.
/// </summary>
public sealed class TtsService : IDisposable
{
    private readonly object _sync = new();
    private SpeechSynthesizer? _synthesizer;
    private Process? _activePlaybackProcess;
    private CancellationTokenSource? _cts;

    public void SpeakAsync(FrogConfig config, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        Stop();
        var cleanText = text.Trim();
        var cts = new CancellationTokenSource();
        lock (_sync)
        {
            _cts = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (await TrySpeakWithPiperAsync(config, cleanText, cts.Token).ConfigureAwait(false))
                {
                    return;
                }

                if (cts.IsCancellationRequested)
                {
                    return;
                }

                if (OperatingSystem.IsWindows())
                {
                    SpeakWithWindowsSapi(cleanText);
                }
                else if (OperatingSystem.IsLinux())
                {
                    await SpeakWithLinuxFallbackAsync(config, cleanText, cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Interrupted cleanly.
            }
            catch (Exception ex)
            {
                Logger.Error("TTS playback failed", ex);
            }
        }, cts.Token);
    }

    public void Stop()
    {
        lock (_sync)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;

            if (_activePlaybackProcess is not null)
            {
                try
                {
                    if (!_activePlaybackProcess.HasExited)
                    {
                        _activePlaybackProcess.Kill(entireProcessTree: true);
                    }
                }
                catch { /* ignore */ }
                _activePlaybackProcess.Dispose();
                _activePlaybackProcess = null;
            }

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    NativeMethods.PlaySound(null, IntPtr.Zero, 0);
                }
                catch { /* ignore */ }

                try
                {
                    _synthesizer?.SpeakAsyncCancelAll();
                }
                catch { /* ignore */ }
            }
        }
    }

    private async Task<bool> TrySpeakWithPiperAsync(FrogConfig config, string text, CancellationToken ct)
    {
        var piperExe = PlatformProcess.FindExecutable(config.PiperExecutablePath, "piper");
        var modelPath = ConfigService.ResolvePath(config.PiperModelPath);
        if (string.IsNullOrWhiteSpace(piperExe) || !File.Exists(piperExe) ||
            string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
        {
            return false;
        }

        var tempWav = Path.Combine(Path.GetTempPath(), $"frog_tts_{Guid.NewGuid():N}.wav");
        try
        {
            var psi = new ProcessStartInfo(piperExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(modelPath);
            psi.ArgumentList.Add("--output_file");
            psi.ArgumentList.Add(tempWav);

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.StandardInput.WriteLineAsync(text.AsMemory(), ct).ConfigureAwait(false);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0 || !File.Exists(tempWav))
            {
                return false;
            }

            if (ct.IsCancellationRequested)
            {
                return true;
            }

            await PlayWavFileAsync(tempWav, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            if (File.Exists(tempWav))
            {
                try { File.Delete(tempWav); } catch { /* ignore */ }
            }
        }
    }

    private async Task PlayWavFileAsync(string wavPath, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            NativeMethods.PlaySound(wavPath, IntPtr.Zero, NativeMethods.SND_FILENAME | NativeMethods.SND_SYNC);
            return;
        }

        var player = PlatformProcess.FindExecutable("paplay", "pw-play", "aplay");
        if (string.IsNullOrWhiteSpace(player))
        {
            return;
        }

        await RunTrackedProcessAsync(player, [wavPath], ct).ConfigureAwait(false);
    }

    private async Task SpeakWithLinuxFallbackAsync(FrogConfig config, string text, CancellationToken ct)
    {
        var lang = string.IsNullOrWhiteSpace(config.WhisperLanguage) ? "fr" : config.WhisperLanguage.Trim();
        var espeak = PlatformProcess.FindExecutable("espeak-ng", "espeak");
        if (!string.IsNullOrWhiteSpace(espeak))
        {
            await RunTrackedProcessAsync(espeak, ["-v", lang, text], ct).ConfigureAwait(false);
            return;
        }

        var spdSay = PlatformProcess.FindExecutable("spd-say");
        if (!string.IsNullOrWhiteSpace(spdSay))
        {
            await RunTrackedProcessAsync(spdSay, ["-w", "-l", lang, text], ct).ConfigureAwait(false);
        }
    }

    private async Task RunTrackedProcessAsync(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        var proc = Process.Start(psi);
        if (proc is null)
        {
            return;
        }

        lock (_sync)
        {
            _activePlaybackProcess = proc;
        }

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activePlaybackProcess, proc))
                {
                    _activePlaybackProcess = null;
                }
            }

            proc.Dispose();
        }
    }

    [SupportedOSPlatform("windows")]
    private void SpeakWithWindowsSapi(string text)
    {
        SpeechSynthesizer synth;
        lock (_sync)
        {
            if (_synthesizer is null)
            {
                _synthesizer = new SpeechSynthesizer();
                _synthesizer.SetOutputToDefaultAudioDevice();
                var frVoice = _synthesizer.GetInstalledVoices()
                    .Select(v => v.VoiceInfo)
                    .FirstOrDefault(v => v.Culture.Name.StartsWith("fr", StringComparison.OrdinalIgnoreCase));
                if (frVoice is not null)
                {
                    _synthesizer.SelectVoice(frVoice.Name);
                }

                _synthesizer.Rate = 1;
            }

            synth = _synthesizer;
        }

        synth.SpeakAsync(text);
    }

    public void Dispose()
    {
        Stop();
        if (OperatingSystem.IsWindows())
        {
            lock (_sync)
            {
                _synthesizer?.Dispose();
                _synthesizer = null;
            }
        }
    }
}
