using System.Diagnostics;
using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Whisper.net;
using Whisper.net.Ggml;

namespace PinyinIme.Linux.Services;

/// <summary>
/// Offline Linux speech-to-text service powered by Whisper.net (whisper.cpp) and
/// native Linux CLI audio recorders (<c>pw-record</c> / <c>parecord</c> / <c>arecord</c>).
/// </summary>
public sealed class LinuxVoiceRecognitionService : IDisposable
{
    private const int SampleRate = 16000;
    private readonly IScriptConverter _scriptConverter;
    private readonly object _recordLock = new();
    private readonly object _factoryLock = new();

    private Process? _recorderProcess;
    private string? _tempWavPath;
    private bool _isRecording;

    private WhisperFactory? _cachedFactory;
    private VoiceModelSize? _cachedModelSize;
    private bool _disposed;

    public LinuxVoiceRecognitionService(IScriptConverter scriptConverter)
    {
        _scriptConverter = scriptConverter ?? throw new ArgumentNullException(nameof(scriptConverter));
    }

    public bool IsRecording
    {
        get
        {
            lock (_recordLock) return _isRecording;
        }
    }

    public static string ModelsDirectory
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                return Path.Combine(home, ".config", "PinyinIme", "models", "whisper");
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PinyinIme",
                "models",
                "whisper");
        }
    }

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
            await using var modelStream = await downloader
                .GetGgmlModelAsync(ggmlType, QuantizationType.NoQuantization, cancellationToken)
                .ConfigureAwait(false);
            await using var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long totalRead = 0;
            int read;
            while ((read = await modelStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                totalRead += read;
                progress?.Report(Math.Min(0.99, (double)totalRead / expectedBytes));
            }

            await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            fileStream.Close();

            File.Move(tempPath, targetPath, overwrite: true);
            progress?.Report(1.0);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup errors.
            }

            throw;
        }
    }

    public static string? DetectRecorderTool()
    {
        string[] candidates = ["pw-record", "parecord", "arecord"];
        foreach (var tool in candidates)
        {
            if (IsExecutableInPath(tool))
            {
                return tool;
            }
        }

        return null;
    }

    public void StartRecording()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_recordLock)
        {
            if (_isRecording)
            {
                return;
            }

            var recorder = DetectRecorderTool();
            if (recorder is null)
            {
                throw new InvalidOperationException(
                    "No Linux audio recorder found. Please install PipeWire (pw-record), PulseAudio (parecord), or ALSA (arecord).");
            }

            var wavPath = Path.Combine(Path.GetTempPath(), $"pinyinvg-voice-{Guid.NewGuid():N}.wav");
            var args = recorder switch
            {
                "pw-record" => $"--format=s16 --rate={SampleRate} --channels=1 \"{wavPath}\"",
                "parecord" => $"--format=s16le --rate={SampleRate} --channels=1 --file-format=wav \"{wavPath}\"",
                _ => $"-f S16_LE -r {SampleRate} -c 1 -t wav \"{wavPath}\""
            };

            var psi = new ProcessStartInfo
            {
                FileName = recorder,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };

            var process = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start audio recorder '{recorder}'.");

            _recorderProcess = process;
            _tempWavPath = wavPath;
            _isRecording = true;
        }
    }

    public void CancelRecording()
    {
        Process? proc;
        string? wavPath;

        lock (_recordLock)
        {
            proc = _recorderProcess;
            wavPath = _tempWavPath;
            _recorderProcess = null;
            _tempWavPath = null;
            _isRecording = false;
        }

        StopProcessCleanly(proc);
        TryDeleteFile(wavPath);
    }

    public async Task<string> StopAndTranscribeAsync(
        VoiceModelSize modelSize,
        ChineseScriptMode scriptMode,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Process? proc;
        string? wavPath;

        lock (_recordLock)
        {
            proc = _recorderProcess;
            wavPath = _tempWavPath;
            _recorderProcess = null;
            _tempWavPath = null;
            _isRecording = false;
        }

        try
        {
            StopProcessCleanly(proc);

            if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath))
            {
                return string.Empty;
            }

            // Brief wait to ensure recorder flushed WAV file to disk
            await Task.Delay(80, cancellationToken).ConfigureAwait(false);

            var samples = ReadWavPcm16ToFloat(wavPath);
            if (samples.Length < SampleRate / 5)
            {
                return string.Empty;
            }

            var factory = GetOrLoadFactory(modelSize);
            using var processor = factory.CreateBuilder()
                .WithLanguage("zh")
                .Build();

            var sb = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
            {
                if (!string.IsNullOrWhiteSpace(segment.Text))
                {
                    sb.Append(segment.Text);
                }
            }

            return VoicePostProcessor.CleanAndConvert(sb.ToString(), _scriptConverter, scriptMode);
        }
        finally
        {
            TryDeleteFile(wavPath);
        }
    }

    private WhisperFactory GetOrLoadFactory(VoiceModelSize size)
    {
        lock (_factoryLock)
        {
            if (_cachedFactory is not null && _cachedModelSize == size)
            {
                return _cachedFactory;
            }

            _cachedFactory?.Dispose();
            _cachedFactory = null;
            _cachedModelSize = null;

            var modelPath = GetModelPath(size);
            if (!File.Exists(modelPath))
            {
                throw new FileNotFoundException("Whisper model not downloaded.", modelPath);
            }

            _cachedFactory = WhisperFactory.FromPath(modelPath);
            _cachedModelSize = size;
            return _cachedFactory;
        }
    }

    private static float[] ReadWavPcm16ToFloat(string wavPath)
    {
        var bytes = File.ReadAllBytes(wavPath);
        if (bytes.Length <= 44)
        {
            return Array.Empty<float>();
        }

        // Locate "data" chunk if standard RIFF/WAVE header is present; fallback to offset 44
        var dataOffset = 44;
        var dataLength = bytes.Length - 44;

        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' && bytes[3] == (byte)'F')
        {
            var pos = 12;
            while (pos + 8 <= bytes.Length)
            {
                var chunkId = Encoding.ASCII.GetString(bytes, pos, 4);
                var chunkSize = BitConverter.ToInt32(bytes, pos + 4);
                if (chunkId == "data")
                {
                    dataOffset = pos + 8;
                    dataLength = chunkSize > 0
                        ? Math.Min(chunkSize, bytes.Length - dataOffset)
                        : bytes.Length - dataOffset;
                    break;
                }

                if (chunkSize < 0)
                {
                    break;
                }

                pos += 8 + chunkSize + (chunkSize & 1);
            }
        }

        if (dataOffset >= bytes.Length || dataLength < 2)
        {
            return Array.Empty<float>();
        }

        var sampleCount = dataLength / 2;
        var samples = new float[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            var sample = BitConverter.ToInt16(bytes, dataOffset + (i * 2));
            samples[i] = sample / 32768f;
        }

        return samples;
    }

    private static void StopProcessCleanly(Process? proc)
    {
        if (proc is null)
        {
            return;
        }

        try
        {
            if (!proc.HasExited)
            {
                // Send SIGINT on Linux so pw-record/parecord/arecord finalize WAV header cleanly
                if (OperatingSystem.IsLinux())
                {
                    try
                    {
                        using var kill = Process.Start(new ProcessStartInfo
                        {
                            FileName = "kill",
                            Arguments = $"-INT {proc.Id}",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                        kill?.WaitForExit(500);
                    }
                    catch
                    {
                        // Fallback to Kill below.
                    }

                    if (!proc.WaitForExit(800))
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(500);
                    }
                }
                else
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(500);
                }
            }
        }
        catch
        {
            // Ignore process shutdown errors.
        }
        finally
        {
            proc.Dispose();
        }
    }

    private static bool IsExecutableInPath(string command)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar))
        {
            return false;
        }

        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, command);
                if (File.Exists(candidate))
                {
                    return true;
                }
            }
            catch
            {
                // Skip invalid PATH segments.
            }
        }

        return false;
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelRecording();
        lock (_factoryLock)
        {
            _cachedFactory?.Dispose();
            _cachedFactory = null;
        }
    }
}
