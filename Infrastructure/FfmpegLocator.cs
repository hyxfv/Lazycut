namespace LazyCut.Infrastructure;

public static class FfmpegLocator
{
    private static string? _cachedFfmpeg;
    private static string? _cachedFfprobe;

    public static string? ResolveFfmpeg() => _cachedFfmpeg ??= ResolveBinary("ffmpeg.exe");
    public static string? ResolveFfprobe() => _cachedFfprobe ??= ResolveBinary("ffprobe.exe");

    public static bool IsAvailable(out string message)
    {
        var ffmpeg = ResolveFfmpeg();
        var ffprobe = ResolveFfprobe();

        if (ffmpeg == null || ffprobe == null)
        {
            message = "FFmpeg/FFprobe not found. Run setup-ffmpeg.ps1 or place ffmpeg.exe and ffprobe.exe in /bin.";
            return false;
        }

        message = "Ready";
        return true;
    }

    private static string? ResolveBinary(string exeName)
    {
        string localBin = Path.Combine(AppContext.BaseDirectory, "bin", exeName);
        if (File.Exists(localBin)) return localBin;

        string localRoot = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(localRoot)) return localRoot;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }
}
