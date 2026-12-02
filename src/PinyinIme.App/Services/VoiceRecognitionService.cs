using System.IO;
using System.Net.Http;
using System.Text;
using NAudio.Wave;
using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Whisper.net;
using Whisper.net.Ggml;

namespace PinyinIme.App.Services;

public sealed record AudioInputDevice(int DeviceNumber, string Name);

public sealed class VoiceRecognitionService : IDisposable
{
    private const int SampleRate = 16000;
    private const int MaxRecordingSeconds = 60;
    private const int MaxPcmBytes = SampleRate * 2 * MaxRecordingSeconds; // 16kHz * 16-bit mono * 60s

    private readonly IScriptConverter _scriptConverter;
    private readonly object _audioLock = new();
    private readonly object _factoryLock = new();

    private WaveInEvent? _waveIn;
    private MemoryStream? _pcmStream;
    private bool _isRecording;

    private WhisperFactory? _cachedFactory;
    private VoiceModelSize? _cachedModelSize;
    private bool _disposed;

    public VoiceRecognitionService(IScriptConverter scriptConverter)
    {
        _scriptConverter = scriptConverter ?? throw new ArgumentNullException(nameof(scriptConverter));
    }

    public event Action<double>? AudioLevelChanged;

    public bool IsRecording
    {
        get
        {
            lock (_audioLock) return _isRecording;
        }
    }

    public static string ModelsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PinyinIme",
        "models");

    public static string GetModelPath(VoiceModelSize size)
    {
        var fileName = size switch
        {
            VoiceModelSize.Tiny => "ggml-tiny.bin",
            VoiceModelSize.Small => "ggml-small.bin",
            _ => "ggml-base.bin"
        };
        return Path.Combine(ModelsDirectory, fileName);
    }

    public static bool IsModelDownloaded(VoiceModelSize size)
    {
        var path = GetModelPath(size);
        return File.Exists(path) && new FileInfo(path).Length > 10 * 1024 * 1024;
    }

    public static IReadOnlyList<AudioInputDevice> GetInputDevices()
    {
        var list = new List<AudioInputDevice>();
        var count = WaveInEvent.DeviceCount;
        for (var i = 0; i < count; i++)
        {
            try
            {
                var caps = WaveInEvent.GetCapabilities(i);
                list.Add(new AudioInputDevice(i, caps.ProductName));
            }
            catch
            {
                // Skip unavailable audio devices.
            }
        }

        return list;
    }

    public static async Task DownloadModelAsync(
        VoiceModelSize size,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(ModelsDirectory);
        var targetPath = GetModelPath(size);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        var ggmlType = size switch
        {
            VoiceModelSize.Tiny => GgmlType.Tiny,
            VoiceModelSize.Small => GgmlType.Small,
            _ => GgmlType.Base
        };

        var expectedBytes = size switch
        {
            VoiceModelSize.Tiny => 77_700_000L,
            VoiceModelSize.Small => 487_600_000L,
            _ => 147_950_000L
        };

        try
        {
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            var downloader = new WhisperGgmlDownloader(httpClient);
            await using var modelStream = await downloader.GetGgmlModelAsync(ggmlType, QuantizationType.NoQuantization, cancellationToken);
            await using var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;

            while ((bytesRead = await modelStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                totalRead += bytesRead;
                var pct = Math.Min(0.99, (double)totalRead / expectedBytes);
                progress?.Report(pct);
            }

            await fileStream.FlushAsync(cancellationToken);
            fileStream.Close();

            File.Move(tempPath, targetPath, overwrite: true);
            progress?.Report(1.0);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
            throw;
        }
    }

    public void StartRecording(int deviceNumber = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_audioLock)
        {
            if (_isRecording) return;

            if (WaveInEvent.DeviceCount == 0)
            {
                throw new InvalidOperationException("Không tìm thấy micro nào trên máy tính.");
            }

            var safeDevice = Math.Clamp(deviceNumber, 0, WaveInEvent.DeviceCount - 1);
            _pcmStream?.Dispose();
            _pcmStream = new MemoryStream(SampleRate * 2 * 10);

            _waveIn = new WaveInEvent
            {
                DeviceNumber = safeDevice,
                WaveFormat = new WaveFormat(SampleRate, 16, 1),
                BufferMilliseconds = 60
            };

            _waveIn.DataAvailable += OnAudioDataAvailable;
            _waveIn.StartRecording();
            _isRecording = true;
        }
    }

    public void CancelRecording()
    {
        lock (_audioLock)
        {
            StopWaveInLocked();
            _pcmStream?.Dispose();
            _pcmStream = null;
        }

        AudioLevelChanged?.Invoke(0.0);
    }

    public async Task<string> StopAndTranscribeAsync(
        VoiceModelSize modelSize,
        ChineseScriptMode scriptMode,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        byte[] pcmBytes;
        lock (_audioLock)
        {
            StopWaveInLocked();
            pcmBytes = _pcmStream?.ToArray() ?? Array.Empty<byte>();
            _pcmStream?.Dispose();
            _pcmStream = null;
        }

        AudioLevelChanged?.Invoke(0.0);

        if (pcmBytes.Length < SampleRate / 2) // < 0.25s audio
        {
            return string.Empty;
        }

        var modelPath = GetModelPath(modelSize);
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("Chưa tải model giọng nói Whisper.", modelPath);
        }

        return await Task.Run(async () =>
        {
            var factory = GetOrCreateFactory(modelSize, modelPath);
            using var processor = factory.CreateBuilder()
                .WithLanguage("zh")
                .WithPrompt("以下是普通话的句子。")
                .Build();

            using var wavStream = WrapPcmAsWav(pcmBytes);
            var sb = new StringBuilder();

            await foreach (var segment in processor.ProcessAsync(wavStream, cancellationToken))
            {
                if (!string.IsNullOrWhiteSpace(segment.Text))
                {
                    sb.Append(segment.Text);
                }
            }

            return VoicePostProcessor.CleanAndConvert(sb.ToString(), _scriptConverter, scriptMode);
        }, cancellationToken);
    }

    private WhisperFactory GetOrCreateFactory(VoiceModelSize modelSize, string modelPath)
    {
        lock (_factoryLock)
        {
            if (_cachedFactory is not null && _cachedModelSize == modelSize)
            {
                return _cachedFactory;
            }

            _cachedFactory?.Dispose();
            _cachedFactory = WhisperFactory.FromPath(modelPath);
            _cachedModelSize = modelSize;
            return _cachedFactory;
        }
    }

    private void OnAudioDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;

        // Compute RMS level for live UI meter
        double sumSquares = 0;
        var sampleCount = e.BytesRecorded / 2;
        for (var i = 0; i < e.BytesRecorded - 1; i += 2)
        {
            short sample = (short)(e.Buffer[i] | (e.Buffer[i + 1] << 8));
            double norm = sample / 32768.0;
            sumSquares += norm * norm;
        }

        var rms = sampleCount > 0 ? Math.Sqrt(sumSquares / sampleCount) : 0.0;
        var visualLevel = Math.Clamp(rms * 4.5, 0.0, 1.0);
        AudioLevelChanged?.Invoke(visualLevel);

        lock (_audioLock)
        {
            if (_isRecording && _pcmStream is not null && _pcmStream.Length + e.BytesRecorded <= MaxPcmBytes)
            {
                _pcmStream.Write(e.Buffer, 0, e.BytesRecorded);
            }
        }
    }

    private void StopWaveInLocked()
    {
        _isRecording = false;
        if (_waveIn is not null)
        {
            _waveIn.DataAvailable -= OnAudioDataAvailable;
            try { _waveIn.StopRecording(); } catch { }
            _waveIn.Dispose();
            _waveIn = null;
        }
    }

    private static MemoryStream WrapPcmAsWav(byte[] pcmBytes)
    {
        var ms = new MemoryStream(pcmBytes.Length + 44);
        using (var writer = new WaveFileWriter(ms, new WaveFormat(SampleRate, 16, 1)))
        {
            writer.Write(pcmBytes, 0, pcmBytes.Length);
            writer.Flush();
        }

        // WaveFileWriter closes ms on Dispose in NAudio — copy to a fresh open MemoryStream
        return new MemoryStream(ms.ToArray(), writable: false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelRecording();
        lock (_factoryLock)
        {
            _cachedFactory?.Dispose();
            _cachedFactory = null;
            _cachedModelSize = null;
        }
    }
}
