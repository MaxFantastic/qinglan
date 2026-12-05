using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace Qinglan;

public static class AppPaths
{
    public static readonly string Root = Environment.GetEnvironmentVariable("QINGLAN_DATA_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QinglanPrototype");
    public static readonly string Cache = Path.Combine(Root, "Thumbnails");
    static AppPaths() { Directory.CreateDirectory(Root); Directory.CreateDirectory(Cache); }
    public static string Key(PhotoItem item, int size) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"v2|{item.Path}|{item.Length}|{item.Modified.Ticks}|{size}")));
    public static void TrimCache()
    {
        try
        {
            var files = new DirectoryInfo(Cache).GetFiles("*.png").OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
            long bytes = 0;
            foreach (var file in files)
            {
                bytes += file.Length;
                if (bytes <= 384L * 1024 * 1024) continue;
                try { file.Delete(); File.Delete(Path.ChangeExtension(file.FullName, ".json")); } catch { }
            }
        }
        catch { }
    }
}

public sealed class PhotoItem
{
    public string Path { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public long Length { get; init; }
    public DateTime Modified { get; init; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? Error { get; set; }
    public bool IsFavorite { get; set; }
    public string? DisplayPath { get; set; }
    public double Ratio => Width > 0 && Height > 0 ? Math.Clamp((double)Width / Height, .22, 5) : 1;
    public static PhotoItem FromFile(string path)
    {
        var info = new FileInfo(path);
        return new PhotoItem { Path = info.FullName, Length = info.Length, Modified = info.LastWriteTimeUtc };
    }
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    { ".jpg", ".jpeg", ".jfif", ".png", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif", ".jxl", ".svg", ".psd", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2" };
}

public sealed record DecodeRequest(string Path, string Output, int Size);
public sealed record DecodeReply(bool Ok, string? Output = null, int Width = 0, int Height = 0, string? Format = null, string? Error = null);

public static class DecoderWorker
{
    public static int Run()
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(false);
        ResourceLimits.Memory = 48UL * 1024 * 1024;
        ResourceLimits.Area = 8UL * 1024 * 1024;
        ResourceLimits.MaxMemoryRequest = 48UL * 1024 * 1024;
        ResourceLimits.Disk = 512UL * 1024 * 1024;
        ResourceLimits.Thread = 1;
        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            DecodeReply reply;
            try
            {
                var request = JsonSerializer.Deserialize<DecodeRequest>(line) ?? throw new InvalidDataException("请求为空");
                reply = Decode(request);
            }
            catch (Exception ex) { reply = new(false, Error: FriendlyError(ex)); }
            Console.WriteLine(JsonSerializer.Serialize(reply));
        }
        return 0;
    }
    internal static DecodeReply Decode(DecodeRequest request)
    {
        if (request.Size < 32 || request.Size > PreviewService.MaxLongEdge) throw new InvalidDataException("预览尺寸无效");
        var info = new MagickImageInfo(request.Path);
        if ((ulong)info.Width * info.Height > 200_000_000) throw new InvalidDataException("图片超过测试版的 2 亿像素上限");
        int width = (int)info.Width, height = (int)info.Height;
        int effectiveSize = request.Size;
        if (effectiveSize > PreviewService.MaxNormalEdge)
            effectiveSize = Math.Min(effectiveSize, PreviewService.MaxEdgeForDimensions(width, height));
        var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
        // libjpeg can also upscale when given a size hint larger than the source.
        // Use the hint only when it actually saves work on an oversized JPEG.
        if (info.Width > effectiveSize * 2 || info.Height > effectiveSize * 2)
            settings.SetDefine(MagickFormat.Jpeg, "size", $"{effectiveSize * 2}x{effectiveSize * 2}");
        using var image = new MagickImage(request.Path, settings);
        if ((int)image.Orientation is >= 5 and <= 8) (width, height) = (height, width);
        image.AutoOrient();
        image.Thumbnail(new MagickGeometry((uint)effectiveSize, (uint)effectiveSize) { Greater = true });
        if (image.GetColorProfile() is { } profile)
        {
            try { image.TransformColorSpace(profile, ColorProfiles.SRGB); }
            catch { image.ColorSpace = ColorSpace.sRGB; }
        }
        else
        {
            image.ColorSpace = ColorSpace.sRGB;
        }
        image.Strip();
        image.Format = MagickFormat.Png;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(request.Output)!);
        var temp = request.Output + "." + Environment.ProcessId + ".tmp";
        try { image.Write(temp, MagickFormat.Png); File.Move(temp, request.Output, true); }
        finally { try { File.Delete(temp); } catch { } }
        var reply = new DecodeReply(true, request.Output, width, height, info.Format.ToString());
        File.WriteAllText(System.IO.Path.ChangeExtension(request.Output, ".json"), JsonSerializer.Serialize(reply));
        return reply;
    }
    private static string FriendlyError(Exception ex)
    {
        if (ex is FileNotFoundException or DirectoryNotFoundException) return "文件已移动或不存在";
        if (ex is UnauthorizedAccessException) return "无法读取此文件";
        if (ex is InvalidDataException) return ex.Message;
        if (ex is MagickMissingDelegateErrorException) return "此格式暂时无法解码";
        if (ex is MagickException) return "文件损坏或此格式暂不受支持";
        return "无法生成图片预览";
    }
}

internal sealed class DecoderScratch : IDisposable
{
    private readonly string _path = Path.Combine(AppPaths.Root, "DecodeScratch", Guid.NewGuid().ToString("N"));
    public DecoderScratch(ProcessStartInfo start)
    {
        Directory.CreateDirectory(_path);
        start.Environment["MAGICK_MAP_LIMIT"] = "0"; start.Environment["MAGICK_TEMPORARY_PATH"] = _path;
    }
    public void Dispose()
    {
        try
        {
            var root = Path.GetFullPath(Path.Combine(AppPaths.Root, "DecodeScratch")) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(_path).StartsWith(root, StringComparison.OrdinalIgnoreCase)) Directory.Delete(_path, true);
        }
        catch { }
    }
}

internal sealed class DecoderClient : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private readonly Timer _idle;
    private bool _busy, _disposed;
    private int _requests;
    private DecoderScratch? _scratch;
    internal bool IsRunning { get { lock (_gate) return _process is { HasExited: false }; } }
    public DecoderClient() => _idle = new Timer(_ => { lock (_gate) if (!_busy) Stop(); }, null, Timeout.Infinite, Timeout.Infinite);
    private void Start()
    {
        Stop();
        var start = new ProcessStartInfo(Environment.ProcessPath!, "--worker")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        // Keep large native pixel caches on temporary disk instead of memory-mapped pages.
        _scratch = new DecoderScratch(start);
        _process = Process.Start(start) ?? throw new IOException("解码进程未能启动");
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
    }
    public async Task<DecodeReply> DecodeAsync(DecodeRequest request, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var canceled = timeout.Token.Register(() => { lock (_gate) Stop(false); });
        try
        {
            Process process;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this); timeout.Token.ThrowIfCancellationRequested();
                _busy = true; _idle.Change(Timeout.Infinite, Timeout.Infinite);
                if (_process == null || _process.HasExited) Start();
                process = _process!;
            }
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            return line == null ? throw new IOException("解码进程已退出") : JsonSerializer.Deserialize<DecodeReply>(line) ?? throw new IOException("解码结果为空");
        }
        catch
        {
            lock (_gate) Stop(); token.ThrowIfCancellationRequested();
            return new(false, Error: timeout.IsCancellationRequested ? "图片解码超时，可继续浏览其他图片" : "解码进程已恢复，请重试此图片");
        }
        finally
        {
            lock (_gate)
            {
                _busy = false;
                if (++_requests >= 24 || (_process is { HasExited: false } && NativeBytes() > 160L * 1024 * 1024)) Stop();
                if (!_disposed) _idle.Change(1200, Timeout.Infinite);
            }
        }
    }
    private long NativeBytes() { try { _process?.Refresh(); return _process?.PrivateMemorySize64 ?? 0; } catch { return 0; } }
    private void Stop(bool wait = true)
    {
        var process = _process; var scratch = _scratch; _process = null; _scratch = null;
        _requests = 0;
        void Release()
        {
            try { if (process is { HasExited: false }) process.Kill(true); } catch { }
            try { process?.WaitForExit(500); } catch { }
            process?.Dispose(); scratch?.Dispose();
        }
        if (wait) Release(); else _ = Task.Run(Release);
    }
    public void Dispose() { lock (_gate) { _disposed = true; _idle.Dispose(); Stop(false); } }
}

public sealed class ImageService : IDisposable
{
    private readonly Channel<DecoderClient> _available;
    private readonly DecoderClient[] _clients;
    private volatile bool _disposed;
    internal int ActiveWorkerCount => _clients.Count(client => client.IsRunning);
    public ImageService(int workers = 1)
    {
        _available = Channel.CreateBounded<DecoderClient>(workers);
        _clients = Enumerable.Range(0, workers).Select(_ => new DecoderClient()).ToArray();
        foreach (var client in _clients) _available.Writer.TryWrite(client);
        _ = Task.Run(AppPaths.TrimCache);
    }
    public async Task<DecodeReply> DecodeAsync(PhotoItem item, int size, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string path = System.IO.Path.Combine(AppPaths.Cache, AppPaths.Key(item, size) + ".png");
        var metadata = System.IO.Path.ChangeExtension(path, ".json");
        try
        {
            if (File.Exists(path) && File.Exists(metadata))
            {
                var cached = JsonSerializer.Deserialize<DecodeReply>(await File.ReadAllTextAsync(metadata, token));
                if (cached?.Ok == true) return cached with { Output = path };
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        var client = await _available.Reader.ReadAsync(token).ConfigureAwait(false);
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ImageService));
            return await client.DecodeAsync(new(item.Path, path, size), token).ConfigureAwait(false);
        }
        finally { if (!_disposed) _available.Writer.TryWrite(client); }
    }
    public static BitmapSource LoadBitmap(string path)
    {
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        using (var stream = File.OpenRead(path)) { image.StreamSource = stream; image.EndInit(); image.Freeze(); }
        return image;
    }
    public void Dispose() { _disposed = true; foreach (var client in _clients) client.Dispose(); }
}

public sealed class BitmapLru
{
    private readonly long _maxBytes;
    private long _bytes;
    private readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Bitmap, long Bytes)>> _map = new();
    private readonly LinkedList<(string Key, BitmapSource Bitmap, long Bytes)> _order = new();
    public BitmapLru(long maxBytes = 24L * 1024 * 1024) => _maxBytes = maxBytes;
    public BitmapSource? Get(string key)
    {
        if (!_map.TryGetValue(key, out var node)) return null;
        _order.Remove(node); _order.AddFirst(node); return node.Value.Bitmap;
    }
    public void Put(string key, BitmapSource bitmap)
    {
        if (_map.ContainsKey(key)) return;
        var bytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
        var node = _order.AddFirst((key, bitmap, bytes)); _map.Add(key, node); _bytes += bytes;
        while (_bytes > _maxBytes && _order.Last is { } last)
        { _bytes -= last.Value.Bytes; _map.Remove(last.Value.Key); _order.RemoveLast(); }
    }
    public void Clear() { _map.Clear(); _order.Clear(); _bytes = 0; }
    public void Remove(string key)
    {
        if (!_map.Remove(key, out var node)) return;
        _order.Remove(node); _bytes -= node.Value.Bytes;
    }
    public long Bytes => _bytes;
}
