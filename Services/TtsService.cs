using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FrogHub.Models;

namespace FrogHub.Services;

public sealed class TtsService : IDisposable
{
    private readonly object _sync = new();
    private SpeechSynthesizer? _synthesizer;
    private SoundPlayer? _soundPlayer;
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

                if (!cts.IsCancellationRequested)
                {
                    SpeakWithWindowsSapi(cleanText);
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

            try
            {
                _soundPlayer?.Stop();
                _soundPlayer?.Dispose();
                _soundPlayer = null;
            }
            catch
            {
                // Ignore.
            }

            try
            {
                _synthesizer?.SpeakAsyncCancelAll();
            }
            catch
            {
                // Ignore.
            }
        }
    }

    private async Task<bool> TrySpeakWithPiperAsync(FrogConfig config, string text, CancellationToken ct)
    {
        var piperExe = ConfigService.ResolvePath(config.PiperExecutablePath);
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
                Arguments = $"--model \"{modelPath}\" --output_file \"{tempWav}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Encoding.UTF8
            };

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

            var player = new SoundPlayer(tempWav);
            lock (_sync)
            {
                _soundPlayer = player;
            }

            player.PlaySync();
            return true;
        }
        finally
        {
            lock (_sync)
            {
                _soundPlayer?.Dispose();
                _soundPlayer = null;
            }

            if (File.Exists(tempWav))
            {
                try { File.Delete(tempWav); } catch { /* ignore */ }
            }
        }
    }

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
        lock (_sync)
        {
            _synthesizer?.Dispose();
            _synthesizer = null;
        }
    }
}
