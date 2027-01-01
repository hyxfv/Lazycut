using System.Diagnostics;
using System.Globalization;
using LazyCut.Core;
using LazyCut.Infrastructure;

namespace LazyCut.Services;

public sealed class VideoTrimService
{
    public ProcessStartInfo BuildStartInfo(TrimRequest request, string tempOutputFile)
    {
        var start = request.StartSeconds;
        var end = request.EndSeconds;
        if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start)
            throw new ArgumentOutOfRangeException(nameof(request), "The selected trim range is invalid.");

        var duration = end - start;
        var psi = new ProcessStartInfo
        {
            FileName = FfmpegLocator.ResolveFfmpeg() ?? "ffmpeg.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        void Add(string value) => psi.ArgumentList.Add(value);
        Add("-hide_banner"); Add("-y");
        Add("-threads"); Add("0");
        Add("-ss"); Add(start.ToString("0.########", CultureInfo.InvariantCulture));
        Add("-i"); Add(request.InputPath);
        Add("-t"); Add(duration.ToString("0.########", CultureInfo.InvariantCulture));
        Add("-map"); Add("0:v:0");
        Add("-map"); Add("0:a?");
        Add("-sn"); Add("-dn");

        bool hasCrop = request.Crop is { Width: >= 2, Height: >= 2 };
        bool useStreamCopy = !request.Compress && !hasCrop;

        if (useStreamCopy)
        {
            Add("-c"); Add("copy");
            Add("-avoid_negative_ts"); Add("make_zero");
            string extension = Path.GetExtension(tempOutputFile);
            if (extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".m4v", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".mov", StringComparison.OrdinalIgnoreCase))
            {
                Add("-movflags"); Add("+faststart");
            }
        }
        else
        {
            if (hasCrop && request.Crop is { } c)
            {
                int cropW = Math.Max(2, (c.Width / 2) * 2);
                int cropH = Math.Max(2, (c.Height / 2) * 2);
                int cropX = Math.Max(0, (c.X / 2) * 2);
                int cropY = Math.Max(0, (c.Y / 2) * 2);
                Add("-vf"); Add($"crop={cropW}:{cropH}:{cropX}:{cropY}");
            }

            Add("-c:v"); Add("libx264");
            Add("-preset"); Add("veryfast");
            Add("-crf"); Add(request.Compress ? "26" : "19");
            Add("-pix_fmt"); Add("yuv420p");
            Add("-c:a"); Add("aac");
            Add("-b:a"); Add(request.Compress ? "128k" : "192k");
            Add("-movflags"); Add("+faststart");
        }

        Add("-progress"); Add("pipe:1");
        Add("-nostats");
        Add(tempOutputFile);
        return psi;
    }
}
