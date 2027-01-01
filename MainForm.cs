using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using LazyCut.Core;
using LazyCut.Infrastructure;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LazyCut;

public class MainForm : Form
{
    private readonly WebView2 _webView = new()
    {
        Dock = DockStyle.Fill,
        DefaultBackgroundColor = Color.FromArgb(16, 16, 19)
    };

    private readonly MediaInspector _inspector = new();
    private readonly ExportManager _exportManager = new();
    private readonly RecentFilesStore _recentStore = new();
    private readonly string[] _startupArgs;

    private CancellationTokenSource? _inspectCts;
    private CancellationTokenSource? _exportCts;
    private bool _isExporting;
    private string? _activePlayableFilePath;

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wp, int lp);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;
    private const int WM_NCHITTEST = 0x84;
    private const int ResizeBorder = 6;

    public MainForm(string[] startupArgs)
    {
        _startupArgs = startupArgs;

        Text = "LazyCut";
        string iconPath = Path.Combine(AppContext.BaseDirectory, "assets", "LazyCut.ico");
        if (File.Exists(iconPath))
            Icon = new Icon(iconPath);
        Size = new Size(1160, 760);
        MinimumSize = new Size(880, 600);
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(16, 16, 19);
        StartPosition = FormStartPosition.CenterScreen;

        Controls.Add(_webView);

        HandleCreated += (_, _) => ApplyWindowsNativeChrome();
        Load += async (_, _) =>
        {
            try { await InitializeWebViewAsync(); }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"LazyCut could not initialize its interface.\n\n{ex.Message}", "LazyCut startup error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        };
        SizeChanged += (_, _) => NotifyWindowState();
        FormClosed += (_, _) =>
        {
            _inspectCts?.Cancel();
            _exportCts?.Cancel();
        };
    }

    private void ApplyWindowsNativeChrome()
    {
        try
        {
            int darkMode = 1;
            DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }
        catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            var pt = PointToClient(new Point(m.LParam.ToInt32()));
            bool left = pt.X <= ResizeBorder;
            bool right = pt.X >= ClientSize.Width - ResizeBorder;
            bool top = pt.Y <= ResizeBorder;
            bool bottom = pt.Y >= ClientSize.Height - ResizeBorder;

            if (top && left) { m.Result = (IntPtr)13; return; }
            if (top && right) { m.Result = (IntPtr)14; return; }
            if (bottom && left) { m.Result = (IntPtr)16; return; }
            if (bottom && right) { m.Result = (IntPtr)17; return; }
            if (left) { m.Result = (IntPtr)10; return; }
            if (right) { m.Result = (IntPtr)11; return; }
            if (top) { m.Result = (IntPtr)12; return; }
            if (bottom) { m.Result = (IntPtr)15; return; }
        }
        base.WndProc(ref m);
    }

    private async Task InitializeWebViewAsync()
    {
        string userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LazyCut", "WebView2");

        var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
        await _webView.EnsureCoreWebView2Async(env);

        string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "lazycut.local", wwwroot, CoreWebView2HostResourceAccessKind.Allow);

        _webView.CoreWebView2.AddWebResourceRequestedFilter(
            "https://media.lazycut.local/*", CoreWebView2WebResourceContext.All);
        _webView.CoreWebView2.WebResourceRequested += OnMediaResourceRequested;

        _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;

        _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        _webView.CoreWebView2.NavigationCompleted += async (_, navigation) =>
        {
            if (!navigation.IsSuccess)
            {
                MessageBox.Show(this, $"The LazyCut interface could not be loaded ({navigation.WebErrorStatus}).", "LazyCut", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            SendInitialState();
            string? firstArg = _startupArgs.FirstOrDefault(File.Exists);
            if (firstArg != null)
                await LoadVideoAsync(firstArg);
        };

        _webView.CoreWebView2.Navigate("https://lazycut.local/index.html");
    }

    private void OnMediaResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        string? filePath = _activePlayableFilePath;
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            e.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                Stream.Null, 404, "Not Found", "");
            return;
        }

        try
        {
            var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 262144,
                FileOptions.RandomAccess);

            long totalLength = fs.Length;
            string contentType = GetMimeType(Path.GetExtension(filePath));

            string? rangeHeader = null;
            foreach (var header in e.Request.Headers)
            {
                if (header.Key.Equals("Range", StringComparison.OrdinalIgnoreCase))
                {
                    rangeHeader = header.Value;
                    break;
                }
            }

            if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = rangeHeader["bytes=".Length..].Split('-');
                long start = long.TryParse(parts[0], out long s) ? Math.Clamp(s, 0, Math.Max(0, totalLength - 1)) : 0;
                long end = (parts.Length > 1 && long.TryParse(parts[1], out long endVal))
                    ? Math.Clamp(endVal, start, totalLength - 1)
                    : totalLength - 1;
                long chunkLength = Math.Max(0, end - start + 1);

                var slice = new SubReadStream(fs, start, chunkLength);
                string headers =
                    $"Content-Type: {contentType}\r\n" +
                    $"Accept-Ranges: bytes\r\n" +
                    $"Content-Range: bytes {start}-{end}/{totalLength}\r\n" +
                    $"Content-Length: {chunkLength}";

                e.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                    slice, 206, "Partial Content", headers);
            }
            else
            {
                string headers =
                    $"Content-Type: {contentType}\r\n" +
                    $"Accept-Ranges: bytes\r\n" +
                    $"Content-Length: {totalLength}";

                e.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                    fs, 200, "OK", headers);
            }
        }
        catch
        {
            e.Response = _webView.CoreWebView2.Environment.CreateWebResourceResponse(
                Stream.Null, 500, "Internal Server Error", "");
        }
    }

    private static string GetMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".ogv" or ".ogg" => "video/ogg",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        _ => "video/mp4"
    };

    private void SendInitialState()
    {
        bool ffmpegReady = FfmpegLocator.IsAvailable(out string ffmpegStatus);
        PostToUi("app:init", new
        {
            FfmpegReady = ffmpegReady,
            FfmpegStatus = ffmpegStatus,
            IsMaximized = WindowState == FormWindowState.Maximized,
            Recent = _recentStore.GetAll()
        });
    }

    private void NotifyWindowState()
    {
        if (_webView.CoreWebView2 != null)
            PostToUi("window:state", new { IsMaximized = WindowState == FormWindowState.Maximized });
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            string action = doc.RootElement.GetProperty("action").GetString() ?? "";

            switch (action)
            {
                case "window:close":
                    Close();
                    break;

                case "window:minimize":
                    WindowState = FormWindowState.Minimized;
                    break;

                case "window:maximize":
                    WindowState = WindowState == FormWindowState.Maximized
                        ? FormWindowState.Normal : FormWindowState.Maximized;
                    break;

                case "window:drag":
                    ReleaseCapture();
                    SendMessage(Handle, 0xA1, 0x2, 0);
                    break;

                case "media:drop":
                    if (e.AdditionalObjects != null)
                    {
                        foreach (var obj in e.AdditionalObjects)
                        {
                            if (obj is CoreWebView2File file && !string.IsNullOrEmpty(file.Path))
                            {
                                await LoadVideoAsync(file.Path);
                                break;
                            }
                        }
                    }
                    break;

                case "media:browse":
                    BrowseForVideo();
                    break;

                case "media:openPath":
                    string? path = doc.RootElement.GetProperty("payload").GetString();
                    if (!string.IsNullOrEmpty(path))
                        await LoadVideoAsync(path);
                    break;

                case "media:requestProxyFallback":
                    string? sourcePath = doc.RootElement.GetProperty("payload").GetString();
                    if (!string.IsNullOrEmpty(sourcePath) && File.Exists(sourcePath))
                        await FallbackToProxyAsync(sourcePath);
                    break;

                case "media:export":
                    var req = doc.RootElement.GetProperty("payload").Deserialize<TrimRequest>();
                    if (req is not null) await HandleExportAsync(req, askSavePath: false);
                    break;

                case "media:exportAs":
                    var reqAs = doc.RootElement.GetProperty("payload").Deserialize<TrimRequest>();
                    if (reqAs is not null) await HandleExportAsync(reqAs, askSavePath: true);
                    break;

                case "media:cancel":
                    _exportCts?.Cancel();
                    break;

                case "shell:reveal":
                    string? revealPath = doc.RootElement.GetProperty("payload").GetString();
                    if (!string.IsNullOrEmpty(revealPath) && File.Exists(revealPath))
                    {
                        var explorer = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                        explorer.ArgumentList.Add("/select," + revealPath);
                        Process.Start(explorer);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            PostToUi("app:error", new { message = ex.Message });
        }
    }

    private void BrowseForVideo()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Open Video — LazyCut",
            Multiselect = false,
            Filter = "All Video Files|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.flv;*.wmv;*.m4v;*.ts;*.mts;*.m2ts;*.mpeg;*.mpg;*.3gp;*.ogv;*.vob;*.asf|All Files|*.*"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _ = LoadVideoAsync(dialog.FileName);
        }
    }

    private async Task LoadVideoAsync(string path)
    {
        if (!File.Exists(path))
        {
            PostToUi("app:error", new { message = "File not found on disk." });
            return;
        }

        _inspectCts?.Cancel();
        _inspectCts?.Dispose();
        _inspectCts = new CancellationTokenSource();
        var ct = _inspectCts.Token;

        PostToUi("media:loading", new { fileName = Path.GetFileName(path) });

        try
        {
            var info = await _inspector.InspectAsync(path, ct);
            if (ct.IsCancellationRequested) return;

            _recentStore.Add(path);

            string targetFile = (!string.IsNullOrEmpty(info.PreviewProxyPath) && File.Exists(info.PreviewProxyPath))
                ? info.PreviewProxyPath
                : info.FilePath;
            _activePlayableFilePath = targetFile;

            string streamUrl = $"https://media.lazycut.local/{Guid.NewGuid():N}{Path.GetExtension(targetFile)}";

            PostToUi("media:loaded", new
            {
                info.FilePath,
                info.FileName,
                info.DurationSeconds,
                info.FrameRate,
                info.Width,
                info.Height,
                info.FileSizeBytes,
                info.VideoCodec,
                info.AudioCodec,
                info.IsBrowserNative,
                PlayableUrl = streamUrl
            });

            PostToUi("recent:updated", _recentStore.GetAll());
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PostToUi("app:error", new { message = ex.Message });
        }
    }

    private async Task FallbackToProxyAsync(string sourcePath)
    {
        _inspectCts?.Cancel();
        _inspectCts?.Dispose();
        _inspectCts = new CancellationTokenSource();
        var ct = _inspectCts.Token;

        PostToUi("media:loading", new { fileName = "Preparing compatible preview..." });
        try
        {
            string? proxyPath = await MediaInspector.ForceCreatePreviewProxyAsync(sourcePath, ct);
            if (ct.IsCancellationRequested || string.IsNullOrEmpty(proxyPath))
            {
                PostToUi("app:error", new { message = "Could not decode this video for preview." });
                return;
            }

            _activePlayableFilePath = proxyPath;
            string streamUrl = $"https://media.lazycut.local/{Guid.NewGuid():N}.mp4";
            PostToUi("media:proxyReady", new { PlayableUrl = streamUrl });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            PostToUi("app:error", new { message = ex.Message });
        }
    }

    private async Task HandleExportAsync(TrimRequest req, bool askSavePath)
    {
        if (_isExporting)
        {
            PostToUi("app:error", new { message = "An export is already running." });
            return;
        }

        if (string.IsNullOrWhiteSpace(req.InputPath) || !File.Exists(req.InputPath))
        {
            PostToUi("app:error", new { message = "The source video is no longer available." });
            return;
        }

        bool hasCrop = req.Crop is { Width: >= 2, Height: >= 2 };
        bool effectiveStreamCopy = !req.Compress && !hasCrop;
        string outputPath = ExportManager.BuildDefaultOutputPath(req.InputPath, effectiveStreamCopy);

        if (askSavePath)
        {
            string ext = effectiveStreamCopy ? Path.GetExtension(outputPath) : ".mp4";
            using var sfd = new SaveFileDialog
            {
                Title = "Save Cut Video As",
                InitialDirectory = Path.GetDirectoryName(outputPath),
                FileName = Path.GetFileNameWithoutExtension(outputPath) + ext,
                OverwritePrompt = false,
                Filter = $"Video (*{ext})|*{ext}|All Files|*.*"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK)
            {
                PostToUi("export:canceled", new { });
                return;
            }
            outputPath = sfd.FileName;
        }

        _exportCts?.Dispose();
        _exportCts = new CancellationTokenSource();
        _isExporting = true;
        try
        {
            var finalReq = req with { OutputPath = outputPath };
            var progress = new Progress<ExportProgress>(p => PostToUi("export:progress", p));
            var result = await _exportManager.ExecuteAsync(finalReq, progress, _exportCts.Token);
            PostToUi("export:complete", result);
        }
        finally
        {
            _isExporting = false;
            _exportCts?.Dispose();
            _exportCts = null;
        }
    }

    private void PostToUi(string eventName, object data)
    {
        if (_webView.CoreWebView2 == null) return;
        string json = JsonSerializer.Serialize(new { @event = eventName, data });
        _webView.CoreWebView2.PostWebMessageAsJson(json);
    }

    private sealed class SubReadStream : Stream
    {
        private readonly FileStream _inner;
        private readonly long _start;
        private readonly long _length;
        private long _position;

        public SubReadStream(FileStream inner, long start, long length)
        {
            _inner = inner;
            _start = start;
            _length = length;
            _inner.Seek(start, SeekOrigin.Begin);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long remaining = _length - _position;
            if (remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, remaining);
            int read = _inner.Read(buffer, offset, toRead);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => offset
            };
            _position = Math.Clamp(target, 0, _length);
            _inner.Seek(_start + _position, SeekOrigin.Begin);
            return _position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
