namespace LazyCut.Core;

public record VideoInfo(
    string FilePath,
    string FileName,
    double DurationSeconds,
    double FrameRate,
    int Width,
    int Height,
    long FileSizeBytes,
    string VideoCodec,
    string AudioCodec,
    string ContainerFormat,
    bool IsBrowserNative,
    string? PreviewProxyPath
);

public record CropBox(
    int X,
    int Y,
    int Width,
    int Height
);

public record TrimRequest(
    string InputPath,
    string? OutputPath,
    double StartSeconds,
    double EndSeconds,
    bool Compress,
    CropBox? Crop = null
);

public record ExportProgress(
    double Percent,
    string Status,
    double Speed = 0
);

public record ExportResult(
    bool Success,
    string? OutputPath,
    string? ErrorMessage,
    long OutputSizeBytes = 0,
    double ElapsedSeconds = 0
);
