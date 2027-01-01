using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using LazyCut.Infrastructure;
using LazyCut.Services;

namespace LazyCut.Core;

public sealed class ExportManager
{
    private readonly VideoTrimService _videoService = new();

    public async Task<ExportResult> ExecuteAsync(
        TrimRequest req,
        IProgress<ExportProgress> progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string? ffmpegPath = FfmpegLocator.ResolveFfmpeg();
        if (ffmpegPath is null)
            return new ExportResult(false, null, "ffmpeg.exe was not found. Run setup-ffmpeg.ps1 or add FFmpeg to PATH.");
        if (!File.Exists(req.InputPath))
            return new ExportResult(false, null, "The source video no longer exists.");
        if (!double.IsFinite(req.StartSeconds) || !double.IsFinite(req.EndSeconds) ||
            req.StartSeconds < 0 || req.EndSeconds <= req.StartSeconds)
            return new ExportResult(false, null, "The selected start and end times are invalid.");

        bool hasCrop = req.Crop is { Width: >= 2, Height: >= 2 };
        bool effectiveStreamCopy = !req.Compress && !hasCrop;

        string outputPath = string.IsNullOrWhiteSpace(req.OutputPath)
            ? BuildDefaultOutputPath(req.InputPath, effectiveStreamCopy)
            : Path.GetFullPath(req.OutputPath);

        string inputExtension = Path.GetExtension(req.InputPath);
        if (!effectiveStreamCopy && !string.Equals(Path.GetExtension(outputPath), ".mp4", StringComparison.OrdinalIgnoreCase))
            outputPath = Path.ChangeExtension(outputPath, ".mp4");
        else if (effectiveStreamCopy && !string.Equals(Path.GetExtension(outputPath), inputExtension, StringComparison.OrdinalIgnoreCase))
            outputPath = Path.ChangeExtension(outputPath, inputExtension);

        string inputFullPath = Path.GetFullPath(req.InputPath);
        if (string.Equals(inputFullPath, outputPath, StringComparison.OrdinalIgnoreCase))
            return new ExportResult(false, null, "The output path cannot be the original source video.");

        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return new ExportResult(false, null, "The output folder is invalid.");

        string extension = Path.GetExtension(outputPath);
        if (string.IsNullOrWhiteSpace(extension))
            return new ExportResult(false, null, "The output file must have a video extension.");

        string tempDir = Path.Combine(Path.GetTempPath(), "LazyCut", "Exports", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(tempDir);
        string tempFile = Path.Combine(tempDir, $"{Guid.NewGuid():N}{extension}");

        try
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(outputDirectory);
            string label = req.Compress
                ? (hasCrop ? "Cropping & compressing..." : "Compressing clip...")
                : (hasCrop ? "Cropping clip..." : "Cutting...");
            progress.Report(new ExportProgress(0, label));

            var psi = _videoService.BuildStartInfo(req, tempFile);
            psi.FileName = ffmpegPath;
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start FFmpeg.");
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

            using var cancellationRegistration = ct.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            });

            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            double speed = 0;
            while (true)
            {
                string? line = await process.StandardOutput.ReadLineAsync(ct);
                if (line is null) break;
                if (line.StartsWith("speed=", StringComparison.Ordinal) && line.EndsWith('x') &&
                    double.TryParse(line.AsSpan(6, line.Length - 7), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedSpeed))
                    speed = parsedSpeed;
                else if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                         long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out long outTimeUs))
                {
                    double elapsed = outTimeUs / 1_000_000d;
                    double percent = Math.Clamp(elapsed / (req.EndSeconds - req.StartSeconds) * 100d, 0, 98);
                    string speedLabel = speed > 0 ? $" · {speed:F1}x" : string.Empty;
                    progress.Report(new ExportProgress(percent, $"Cutting {percent:F0}%{speedLabel}", speed));
                }
            }

            await process.WaitForExitAsync(ct);
            string stderr = await stderrTask;
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                string detail = stderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .LastOrDefault(line => !line.StartsWith("frame=", StringComparison.Ordinal))
                    ?? "FFmpeg failed without reporting an error.";
                return new ExportResult(false, null, $"FFmpeg error ({process.ExitCode}): {detail}");
            }

            progress.Report(new ExportProgress(99, "Validating output..."));
            if (!await ValidateOutputAsync(tempFile, req.EndSeconds - req.StartSeconds, effectiveStreamCopy, ct))
                return new ExportResult(false, null, "The exported file failed validation. Your original video has not been changed.");

            outputPath = GetNonConflictingPath(outputPath);
            File.Move(tempFile, outputPath);
            sw.Stop();
            long size = new FileInfo(outputPath).Length;
            progress.Report(new ExportProgress(100, "Completed"));
            return new ExportResult(true, outputPath, null, size, sw.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException)
        {
            return new ExportResult(false, null, "Export canceled.");
        }
        catch (Exception ex)
        {
            return new ExportResult(false, null, ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            try { if (Directory.Exists(tempDir) && !Directory.EnumerateFileSystemEntries(tempDir).Any()) Directory.Delete(tempDir); } catch { }
        }
    }

    private static async Task<bool> ValidateOutputAsync(string path, double requestedDuration, bool fastStreamCopy, CancellationToken ct)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length < 256) return false;
        string? ffprobe = FfmpegLocator.ResolveFfprobe();
        if (ffprobe is null) return true;

        var psi = new ProcessStartInfo
        {
            FileName = ffprobe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "json", path })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi);
        if (process is null) return false;
        using var registration = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        var outputTask = process.StandardOutput.ReadToEndAsync(ct);
        var errorTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        string json = await outputTask;
        _ = await errorTask;
        if (process.ExitCode != 0) return false;

        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("format", out var format) ||
            !format.TryGetProperty("duration", out var durationElement) ||
            !double.TryParse(durationElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double actualDuration))
            return false;

        if (!document.RootElement.TryGetProperty("streams", out var streams) ||
            !streams.EnumerateArray().Any(s => s.TryGetProperty("codec_type", out var type) && type.GetString() == "video"))
            return false;

        if (actualDuration <= 0.05) return false;
        if (fastStreamCopy) return true;
        double tolerance = Math.Max(0.25, requestedDuration * 0.02);
        return Math.Abs(actualDuration - requestedDuration) <= tolerance;
    }

    private static string GetNonConflictingPath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 1; i < 10_000; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        throw new IOException("Could not find an unused output filename.");
    }

    public static string BuildDefaultOutputPath(string inputPath, bool fastStreamCopy = true)
    {
        string directory = Path.GetDirectoryName(inputPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string name = Path.GetFileNameWithoutExtension(inputPath);
        string extension = fastStreamCopy ? Path.GetExtension(inputPath) : ".mp4";
        string candidate = Path.Combine(directory, $"{name}_cut{extension}");
        int counter = 1;
        while (File.Exists(candidate)) candidate = Path.Combine(directory, $"{name}_cut_{counter++}{extension}");
        return candidate;
    }
}
