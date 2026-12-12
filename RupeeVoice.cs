using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace Midna;

/// <summary>
/// Push-to-talk for Rupee: records the microphone to a 16 kHz WAV and transcribes it with a portable whisper.cpp
/// on this PC. Nothing leaves the PC except the one-time download of the pinned runtime and model.
/// </summary>
internal sealed class RupeeVoice(string directory)
{
    // whisper.cpp v1.9.2 CPU build and the multilingual base model, both pinned to their published SHA-256.
    private const string RuntimeUrl = "https://github.com/ggml-org/whisper.cpp/releases/download/v1.9.2/whisper-bin-x64.zip";
    private const string RuntimeHash = "49DCC16DE826F20BD53D44F947A1AE49DFA81F86CAD67A64D80820CB192D674A";
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base-q5_1.bin";
    private const string ModelHash = "422F1AE452ADE6F30A004D7E5C6A43195E4433BC370BF23FAC9CC591F01A8898";
    internal const string DownloadSize = "70 MB";

    private string Folder => Path.Combine(directory, "Rupee", "Whisper");
    private string ModelPath => Path.Combine(Folder, "ggml-base-q5_1.bin");
    private string? Executable => Directory.Exists(Folder)
        ? Directory.EnumerateFiles(Folder, "whisper-cli.exe", SearchOption.AllDirectories).FirstOrDefault() : null;

    internal bool Ready => File.Exists(ModelPath) && Executable is not null;
    internal bool Installing { get; private set; }

    internal async Task Install(Action<string> update, CancellationToken token)
    {
        if (Installing) return;
        Installing = true;
        try
        {
            Directory.CreateDirectory(Folder);
            if (Executable is null)
            {
                update("Downloading whisper.cpp…");
                string archive = Path.Combine(Folder, "whisper-runtime.zip");
                try
                {
                    await RupeeRuntime.DownloadFile(new Uri(RuntimeUrl), archive, RuntimeHash, null, token);
                    await Task.Run(() => ZipFile.ExtractToDirectory(archive, Path.Combine(Folder, "Runtime"), overwriteFiles: true), token);
                }
                finally { if (File.Exists(archive)) File.Delete(archive); }
                if (Executable is null) throw new RupeeException("The whisper.cpp package didn’t contain whisper-cli.exe.");
            }
            if (!File.Exists(ModelPath))
            {
                update("Downloading the speech model…");
                await RupeeRuntime.DownloadFile(new Uri(ModelUrl), ModelPath, ModelHash,
                    percent => update($"Downloading the speech model · {percent}%"), token);
            }
        }
        finally { Installing = false; }
    }

    internal async Task<string> Transcribe(string wave, CancellationToken token)
    {
        if (Executable is not { } executable || !File.Exists(ModelPath)) throw new RupeeException("Voice input isn’t installed.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable),
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        foreach (var argument in new[] { "-m", ModelPath, "-f", wave, "-l", "auto", "-nt", "-np", "-t", threads.ToString() })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new RupeeException("Midna couldn’t start whisper.cpp.");
        using var stop = token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync(token);
        _ = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0) throw new RupeeException("whisper.cpp couldn’t transcribe the recording.");
        // Drop the markers Whisper writes for silence and noise, such as [BLANK_AUDIO] or (music).
        string text = Regex.Replace(await output, @"\[[^\]]*\]|\((?:music|silence|noise|inaudible)[^)]*\)", " ", RegexOptions.IgnoreCase);
        return Regex.Replace(text, @"\s+", " ").Trim();
    }
}

/// <summary>Records the default microphone to a mono 16 kHz PCM WAV file.</summary>
internal sealed class VoiceRecorder : IDisposable
{
    private MediaCapture? capture;
    private LowLagMediaRecording? recording;
    internal string File { get; } = Path.Combine(Path.GetTempPath(), $"Midna-voice-{Guid.NewGuid():N}.wav");
    internal DateTime Started { get; private set; }

    internal async Task Start()
    {
        capture = new MediaCapture();
        await capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            StreamingCaptureMode = StreamingCaptureMode.Audio, MediaCategory = MediaCategory.Speech
        });
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(File));
        var target = await folder.CreateFileAsync(Path.GetFileName(File), CreationCollisionOption.ReplaceExisting);
        var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Auto);
        profile.Audio = AudioEncodingProperties.CreatePcm(16000, 1, 16);
        recording = await capture.PrepareLowLagRecordToStorageFileAsync(profile, target);
        await recording.StartAsync();
        Started = DateTime.UtcNow;
    }

    internal async Task Finish()
    {
        if (recording is { } active)
        {
            recording = null;
            await active.FinishAsync();
        }
        capture?.Dispose();
        capture = null;
    }

    public void Dispose()
    {
        capture?.Dispose();
        capture = null;
        try { System.IO.File.Delete(File); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Trace.WriteLine(error); }
    }
}
