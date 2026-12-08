using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FrogHub.Models;
using Whisper.net;
using Whisper.net.Ggml;

namespace FrogHub.Services;

public sealed class WhisperSttService : IDisposable
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private WhisperFactory? _factory;
    private string? _loadedModelPath;

    public static string GetResolvedModelPath(FrogConfig config) =>
        ConfigService.ResolvePath(config.WhisperModelPath);

    public static bool IsModelAvailable(FrogConfig config)
    {
        var path = GetResolvedModelPath(config);
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
    }

    public async Task<bool> EnsureModelDownloadedAsync(
        FrogConfig config,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var targetPath = GetResolvedModelPath(config);
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        if (File.Exists(targetPath))
        {
            return true;
        }

        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = targetPath + ".downloading";
        try
        {
            progress?.Report("Téléchargement du modèle Whisper local (ggml-base, ~142 Mo)...");
            using var modelStream = await WhisperGgmlDownloader
                .GetGgmlModelAsync(GgmlType.Base, cancellationToken: ct)
                .ConfigureAwait(false);
            await using (var fs = File.Create(tempPath))
            {
                await modelStream.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            progress?.Report("Modèle Whisper prêt.");
            Logger.Info($"Whisper model downloaded to '{targetPath}'");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to download Whisper model", ex);
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
            return false;
        }
    }

    public async Task<string?> TranscribeWavAsync(FrogConfig config, byte[] wavBytes, CancellationToken ct = default)
    {
        var modelPath = GetResolvedModelPath(config);
        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
        {
            return null;
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_factory is null || !string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
            {
                _factory?.Dispose();
                _factory = WhisperFactory.FromPath(modelPath);
                _loadedModelPath = modelPath;
            }
        }
        finally
        {
            _initLock.Release();
        }

        var lang = string.IsNullOrWhiteSpace(config.WhisperLanguage) ? "fr" : config.WhisperLanguage.Trim();
        await using var processor = _factory.CreateBuilder()
            .WithLanguage(lang)
            .Build();

        await using var wavStream = new MemoryStream(wavBytes, writable: false);
        var sb = new StringBuilder();
        await foreach (var segment in processor.ProcessAsync(wavStream, ct).ConfigureAwait(false))
        {
            if (!string.IsNullOrWhiteSpace(segment.Text))
            {
                sb.Append(segment.Text.Trim()).Append(' ');
            }
        }

        var result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    public void Dispose()
    {
        _factory?.Dispose();
        _factory = null;
        _initLock.Dispose();
    }
}
