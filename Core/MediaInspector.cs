using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LazyCut.Infrastructure;

namespace LazyCut.Core;

public sealed class MediaInspector
{
    private static readonly HashSet<string> Mp4AudioCodecs = new(StringComparer.OrdinalIgnoreCase)
        { "aac", "mp3" };
    private static readonly HashSet<string> WebmAudioCodecs = new(StringComparer.OrdinalIgnoreCase)
        { "opus", "vorbis" };

    private readonly ConcurrentDictionary<string, VideoInfo> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<VideoInfo> InspectAsync(string filePath, CancellationToken ct = default)
    {
        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Video file not found.", fullPath);
        var file = new FileInfo(fullPath);
        string key = $"{fullPath}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        if (_cache.TryGetValue(key, out var cached) &&
            (cached.IsBrowserNative || (!string.IsNullOrEmpty(cached.PreviewProxyPath) && File.Exists(cached.PreviewProxyPath))))
            return cached;

        string ffprobe = FfmpegLocator.ResolveFfprobe()
            ?? throw new InvalidOperationException("ffprobe.exe was not found. Run setup-ffmpeg.ps1 or add FFmpeg to PATH.");

        var psi = new ProcessStartInfo
        {
            FileName = ffprobe, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in new[]
        {
            "-v", "error",
            "-probesize", "5000000",
            "-analyzeduration", "5000000",
            "-show_entries",
            "format=format_name,duration:stream=codec_type,codec_name,profile,width,height,pix_fmt,avg_frame_rate,r_frame_rate",
            "-of", "json", fullPath
        }) psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not launch FFprobe.");
        using var registration = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        string json = await stdoutTask;
        string error = await stderrTask;
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException($"Could not inspect video: {error.Trim()}");

        using var document = JsonDocument.Parse(json);
        double duration = 0;
        string container = string.Empty;
        if (document.RootElement.TryGetProperty("format", out var format))
        {
            if (format.TryGetProperty("duration", out var durationProperty))
                double.TryParse(durationProperty.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
            if (format.TryGetProperty("format_name", out var formatProperty))
                container = formatProperty.GetString() ?? string.Empty;
        }

        bool hasVideo = false;
        int width = 0, height = 0;
        double fps = 30;
        string videoCodec = string.Empty, videoProfile = string.Empty, audioCodec = string.Empty, videoPixelFormat = string.Empty;
        if (document.RootElement.TryGetProperty("streams", out var streams))
        {
            foreach (var stream in streams.EnumerateArray())
            {
                string type = stream.TryGetProperty("codec_type", out var typeProperty) ? typeProperty.GetString() ?? string.Empty : string.Empty;
                string codec = stream.TryGetProperty("codec_name", out var codecProperty) ? codecProperty.GetString() ?? string.Empty : string.Empty;
                if (type == "video" && !hasVideo)
                {
                    hasVideo = true;
                    videoCodec = codec;
                    videoProfile = stream.TryGetProperty("profile", out var prof) ? prof.GetString() ?? string.Empty : string.Empty;
                    videoPixelFormat = stream.TryGetProperty("pix_fmt", out var pixelFormat) ? pixelFormat.GetString() ?? string.Empty : string.Empty;
                    if (stream.TryGetProperty("width", out var w) && w.TryGetInt32(out int parsedWidth)) width = parsedWidth;
                    if (stream.TryGetProperty("height", out var h) && h.TryGetInt32(out int parsedHeight)) height = parsedHeight;
                    string? average = stream.TryGetProperty("avg_frame_rate", out var avg) ? avg.GetString() : null;
                    string? real = stream.TryGetProperty("r_frame_rate", out var r) ? r.GetString() : null;
                    fps = ParseFrameRate(average) ?? ParseFrameRate(real) ?? 30;
                }
                else if (type == "audio" && string.IsNullOrEmpty(audioCodec)) audioCodec = codec;
            }
        }

        if (!hasVideo || !double.IsFinite(duration) || duration <= 0.05 || width <= 0 || height <= 0)
            throw new InvalidOperationException("The selected file does not contain a valid video stream.");

        string extension = Path.GetExtension(fullPath);
        bool isStandardH264Profile = string.IsNullOrEmpty(videoProfile) ||
            !videoProfile.Contains("10", StringComparison.OrdinalIgnoreCase);

        bool browserNative =
            ((extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || extension.Equals(".m4v", StringComparison.OrdinalIgnoreCase)) &&
             videoCodec.Equals("h264", StringComparison.OrdinalIgnoreCase) &&
             isStandardH264Profile &&
             IsBrowserPixelFormat(videoPixelFormat) &&
             (string.IsNullOrEmpty(audioCodec) || Mp4AudioCodecs.Contains(audioCodec))) ||
            (extension.Equals(".webm", StringComparison.OrdinalIgnoreCase) &&
             (videoCodec.Equals("vp8", StringComparison.OrdinalIgnoreCase) || videoCodec.Equals("vp9", StringComparison.OrdinalIgnoreCase)) &&
             IsBrowserPixelFormat(videoPixelFormat) &&
             (string.IsNullOrEmpty(audioCodec) || WebmAudioCodecs.Contains(audioCodec)));

        string? proxy = null;
        if (!browserNative)
        {
            proxy = await GetOrCreatePreviewProxyAsync(fullPath, key, videoCodec, videoProfile, audioCodec, videoPixelFormat, ct);
            if (proxy is null)
                throw new InvalidOperationException("This video cannot be previewed. FFmpeg could not create a compatible preview proxy.");
        }

        var result = new VideoInfo(fullPath, Path.GetFileName(fullPath), duration,
            Math.Clamp(fps, 1, 240), width, height, file.Length, videoCodec,
            audioCodec, container, browserNative, proxy);
        _cache[key] = result;
        return result;
    }

    public static async Task<string?> ForceCreatePreviewProxyAsync(string filePath, CancellationToken ct = default)
    {
        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath)) return null;
        var file = new FileInfo(fullPath);
        string key = $"{fullPath}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|forced";
        return await GetOrCreatePreviewProxyAsync(fullPath, key, "", "", "", "", ct);
    }

    private static async Task<string?> GetOrCreatePreviewProxyAsync(
        string inputPath, string cacheKey, string videoCodec, string videoProfile, string audioCodec, string videoPixelFormat, CancellationToken ct)
    {
        string? ffmpeg = FfmpegLocator.ResolveFfmpeg();
        if (ffmpeg is null) return null;
        string previewDirectory = Path.Combine(Path.GetTempPath(), "LazyCut", "Previews");
        Directory.CreateDirectory(previewDirectory);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey)))[..20];
        string proxy = Path.Combine(previewDirectory, $"proxy_{hash}.mp4");
        if (File.Exists(proxy) && new FileInfo(proxy).Length > 256) return proxy;

        bool isStandardH264Profile = string.IsNullOrEmpty(videoProfile) ||
            !videoProfile.Contains("10", StringComparison.OrdinalIgnoreCase);

        bool canRemux = videoCodec.Equals("h264", StringComparison.OrdinalIgnoreCase) &&
            isStandardH264Profile &&
            IsBrowserPixelFormat(videoPixelFormat) &&
            (string.IsNullOrEmpty(audioCodec) || audioCodec.Equals("aac", StringComparison.OrdinalIgnoreCase) ||
             audioCodec.Equals("mp3", StringComparison.OrdinalIgnoreCase));

        if (canRemux)
        {
            string remuxTemp = Path.Combine(previewDirectory, $"proxy_{hash}_{Guid.NewGuid():N}.remux.mp4");
            var remuxArgs = new[]
            {
                "-hide_banner", "-y", "-i", inputPath, "-map", "0:v:0", "-map", "0:a?",
                "-sn", "-dn", "-c", "copy", "-movflags", "+faststart", "-f", "mp4", remuxTemp
            };
            if (await RunProxyProcessAsync(ffmpeg, remuxArgs, remuxTemp, ct))
            {
                File.Move(remuxTemp, proxy, overwrite: true);
                return proxy;
            }
        }

        string transcodeTemp = Path.Combine(previewDirectory, $"proxy_{hash}_{Guid.NewGuid():N}.tmp.mp4");
        var transcodeArgs = new[]
        {
            "-hide_banner", "-y", "-threads", "0", "-i", inputPath, "-map", "0:v:0", "-map", "0:a?",
            "-sn", "-dn", "-vf", "scale=w='min(1280,iw)':h='min(720,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
            "-c:v", "libx264", "-preset", "ultrafast", "-tune", "fastdecode", "-crf", "27", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "96k", "-movflags", "+faststart", transcodeTemp
        };
        if (!await RunProxyProcessAsync(ffmpeg, transcodeArgs, transcodeTemp, ct)) return null;
        File.Move(transcodeTemp, proxy, overwrite: true);
        return proxy;
    }

    private static async Task<bool> RunProxyProcessAsync(
        string ffmpeg, IEnumerable<string> arguments, string tempPath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (string argument in arguments) psi.ArgumentList.Add(argument);

        bool succeeded = false;
        try
        {
            using var process = Process.Start(psi);
            if (process is null) return false;
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            using var registration = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
            var errorTask = process.StandardError.ReadToEndAsync(ct);
            var outputTask = process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            _ = await outputTask;
            string error = await errorTask;
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode == 0 && File.Exists(tempPath) && new FileInfo(tempPath).Length > 256)
            {
                succeeded = true;
                return true;
            }
            System.Diagnostics.Debug.WriteLine($"Preview proxy failed: {error}");
            return false;
        }
        finally
        {
            if (!succeeded)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
    }

    private static bool IsBrowserPixelFormat(string pixelFormat) =>
        pixelFormat.Equals("yuv420p", StringComparison.OrdinalIgnoreCase) ||
        pixelFormat.Equals("yuvj420p", StringComparison.OrdinalIgnoreCase);

    private static double? ParseFrameRate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == "0/0") return null;
        string[] parts = value.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double numerator) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double denominator) && denominator > 0)
            return numerator > 0 ? numerator / denominator : null;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) && result > 0 ? result : null;
    }
}
