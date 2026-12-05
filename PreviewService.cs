using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qinglan;

public sealed record PreviewFrame(BitmapSource Bitmap, int Width, int Height, string Decoder, bool HasAlpha = false);

// Full previews have their own pipeline; gallery requests never occupy its workers.
public sealed class PreviewService : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Task<PreviewFrame>> _pending = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _cache = new();
    private readonly LinkedList<CacheEntry> _order = new();
    private sealed record CacheEntry(string Key, string File, PreviewFrame Frame, long Bytes);
    private readonly SemaphoreSlim _slots = new(1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ImageService _fallback = new(1);
    private readonly long _budget;
    private long _bytes;
    private bool _disposed;
    private static readonly HashSet<string> NativeFormats = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico" };
    public const int DefaultEdge = 1600;
    public PreviewService(long budget = 48L * 1024 * 1024) => _budget = budget;
    public long CachedBytes { get { lock (_gate) return _bytes; } }
    public static int Resolution(double pixels) => pixels <= 960 ? 960 : pixels <= 1280 ? 1280 : pixels <= 1600 ? 1600 : pixels <= 2048 ? 2048 : pixels <= 2560 ? 2560 : pixels <= 3200 ? 3200 : 4096;
    private static string FileKey(PhotoItem item) => AppPaths.Key(item, 0);
    public PreviewFrame? TryGet(PhotoItem item, int size = DefaultEdge)
    {
        lock (_gate)
        {
            string file = FileKey(item);
            var node = _order.First;
            while (node != null)
            {
                var frame = node.Value.Frame;
                if (node.Value.File == file && (size == 0 || Math.Max(frame.Bitmap.PixelWidth, frame.Bitmap.PixelHeight) >= Math.Min(size, Math.Max(frame.Width, frame.Height)))) break;
                node = node.Next;
            }
            if (node == null) return null;
            _order.Remove(node); _order.AddFirst(node); return node.Value.Frame;
        }
    }
    public async Task<PreviewFrame> LoadAsync(PhotoItem item, CancellationToken token = default, int size = DefaultEdge)
    {
        size = Resolution(Math.Clamp(size, 32, 4096));
        string file = FileKey(item), key = file + ":" + size;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task<PreviewFrame> work;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (TryGet(item, size) is { } cached) return cached;
                if (!_pending.TryGetValue(key, out work!))
                {
                    work = DecodeAndCacheAsync(item, key, file, size, token);
                    _pending.Add(key, work);
                    _ = work.ContinueWith(completed =>
                    {
                        _ = completed.Exception; // Observe failures even if the original caller navigated away.
                        lock (_gate) if (_pending.TryGetValue(key, out var current) && current == completed) _pending.Remove(key);
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
            try { return await work.WaitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // A foreground click may join a hover request just as that hover is canceled.
                lock (_gate) if (_pending.TryGetValue(key, out var current) && current == work) _pending.Remove(key);
            }
        }
    }
    private async Task<PreviewFrame> DecodeAndCacheAsync(PhotoItem item, string key, string file, int size, CancellationToken request)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(request, _lifetime.Token);
        var token = linked.Token;
        // The first asynchronous boundary also keeps disk/header access off the UI thread.
        await Task.Yield();
        await _slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            PreviewFrame? frame = null;
            if (NativeFormats.Contains(Path.GetExtension(item.Path)))
            {
                try { frame = await NativePreviewDecoder.LoadAsync(item.Path, size, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (ImageTooLargeException) { throw; }
                catch { /* Unsupported WIC encoding/profile: retain the independent Magick fallback. */ }
            }
            if (frame == null)
            {
                var decoded = await _fallback.DecodeAsync(item, size, token).ConfigureAwait(false);
                if (!decoded.Ok || decoded.Output == null) throw new IOException(decoded.Error ?? "暂时无法预览此图片");
                var bitmap = await Task.Run(() => ImageService.LoadBitmap(decoded.Output), token).ConfigureAwait(false);
                bool hasAlpha = await Task.Run(() => DetectTransparency(bitmap, item.Path), token).ConfigureAwait(false);
                frame = new(bitmap, decoded.Width, decoded.Height, "Magick", hasAlpha);
            }
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!_disposed && !_cache.ContainsKey(key))
                {
                    long bytes = (long)frame.Bitmap.PixelWidth * frame.Bitmap.PixelHeight * 4;
                    if (bytes <= _budget)
                    {
                        // Keep one resolution per file. A late speculative result must not replace a sharper frame.
                        var old = _order.First;
                        while (old != null)
                        {
                            var next = old.Next;
                            if (old.Value.File == file)
                            {
                                if (old.Value.Frame.Bitmap.PixelWidth >= frame.Bitmap.PixelWidth && old.Value.Frame.Bitmap.PixelHeight >= frame.Bitmap.PixelHeight) return old.Value.Frame;
                                Remove(old);
                            }
                            old = next;
                        }
                        var node = _order.AddFirst(new CacheEntry(key, file, frame, bytes)); _cache.Add(key, node); _bytes += bytes;
                        while (_bytes > _budget && _order.Last is { } last)
                            Remove(last);
                    }
                }
            }
            return frame;
        }
        finally { _slots.Release(); }
    }
    private void Remove(LinkedListNode<CacheEntry> node) { _cache.Remove(node.Value.Key); _order.Remove(node); _bytes -= node.Value.Bytes; }
    public void Clear() { lock (_gate) { _cache.Clear(); _order.Clear(); _bytes = 0; } }
    public void Remove(PhotoItem item)
    {
        lock (_gate)
        {
            string file = FileKey(item);
            var node = _order.First;
            while (node != null)
            {
                var next = node.Next;
                if (node.Value.File == file) Remove(node);
                node = next;
            }
        }
    }
    internal static bool DetectTransparency(byte[] bgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < 4) return false;
        int totalPixels = Math.Min(width * height, bgraPixels.Length / 4);
        if (totalPixels <= 0) return false;

        // Check corners and center first for a quick hit on transparent-background assets.
        int[] probes = [0, (width - 1) * 4, ((height - 1) * width) * 4, (totalPixels - 1) * 4, ((height / 2) * width + width / 2) * 4];
        foreach (int offset in probes)
        {
            if (offset >= 0 && offset + 3 < bgraPixels.Length && bgraPixels[offset + 3] < 250)
                return true;
        }

        int step = Math.Max(1, totalPixels / 32768);
        for (int p = 0; p < totalPixels; p += step)
        {
            if (bgraPixels[p * 4 + 3] < 250) return true;
        }
        return false;
    }
    internal static bool DetectTransparency(BitmapSource bitmap, string? path = null)
    {
        if (path != null)
        {
            string ext = Path.GetExtension(path);
            if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".jfif", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (bitmap.Format == PixelFormats.Bgr32 || bitmap.Format == PixelFormats.Bgr24 ||
            bitmap.Format == PixelFormats.Rgb24 || bitmap.Format == PixelFormats.Gray8 ||
            bitmap.Format == PixelFormats.Gray16 || bitmap.Format == PixelFormats.BlackWhite)
            return false;

        var source = bitmap.Format == PixelFormats.Pbgra32 || bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);

        int w = source.PixelWidth, h = source.PixelHeight;
        if (w <= 0 || h <= 0) return false;

        // Sample rows without allocating an entire full-frame managed buffer for huge bitmaps.
        int rowStep = Math.Max(1, h / 128);
        int colStep = Math.Max(1, w / 256);
        byte[] row = new byte[w * 4];
        for (int y = 0; y < h; y += rowStep)
        {
            source.CopyPixels(new System.Windows.Int32Rect(0, y, w, 1), row, row.Length, 0);
            for (int x = 0; x < w; x += colStep)
            {
                if (row[x * 4 + 3] < 250) return true;
            }
        }
        if (h > 1)
        {
            source.CopyPixels(new System.Windows.Int32Rect(0, h - 1, w, 1), row, row.Length, 0);
            for (int x = 0; x < w; x += colStep)
            {
                if (row[x * 4 + 3] < 250) return true;
            }
        }
        return false;
    }
    internal static PreviewFrame LoadNative(string path, int size = DefaultEdge, long nonJpegPixelLimit = 200_000_000)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var header = decoder.Frames[0];
        int width = header.PixelWidth, height = header.PixelHeight;
        if ((long)width * height > 200_000_000) throw new ImageTooLargeException();
        if (decoder is not JpegBitmapDecoder && (long)width * height > nonJpegPixelLimit) throw new NotSupportedException("使用受限后台解码");
        // WIC JPEG/PNG can decode to size. Other large codecs can allocate the full source;
        // use the bounded, recyclable Magick worker for those instead.
        if (decoder is not JpegBitmapDecoder and not PngBitmapDecoder && (long)width * height > 8_000_000)
            throw new NotSupportedException("使用受限后台解码");
        int orientation = 1;
        if (header.Metadata is BitmapMetadata metadata)
        {
            foreach (string query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
            {
                try { if (metadata.GetQuery(query) is ushort value) { orientation = value; break; } } catch { }
            }
        }
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream;
        if (width >= height && width > size) image.DecodePixelWidth = size;
        else if (height > size) image.DecodePixelHeight = size;
        image.EndInit();
        BitmapSource source = image;
        // Honor embedded profiles before detaching the image from its decoder.
        if (header.ColorContexts is { Count: > 0 })
            source = new ColorConvertedBitmap(source, header.ColorContexts[0], new ColorContext(PixelFormats.Bgra32), PixelFormats.Bgra32);
        if (orientation is >= 2 and <= 8)
        {
            // EXIF transforms map source axes to oriented display axes.
            Matrix matrix = orientation switch
            {
                2 => new(-1, 0, 0, 1, 0, 0), 3 => new(-1, 0, 0, -1, 0, 0),
                4 => new(1, 0, 0, -1, 0, 0), 5 => new(0, 1, 1, 0, 0, 0),
                6 => new(0, 1, -1, 0, 0, 0), 7 => new(0, -1, -1, 0, 0, 0),
                _ => new(0, -1, 1, 0, 0, 0)
            };
            source = new TransformedBitmap(source, new MatrixTransform(matrix));
            if (orientation >= 5) (width, height) = (height, width);
        }
        source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        int stride = checked(source.PixelWidth * 4);
        int count = checked(stride * source.PixelHeight); var pixels = Marshal.AllocHGlobal(count);
        try
        {
            // A short-lived native transfer buffer avoids retaining large managed arrays on the LOH.
            source.CopyPixels(System.Windows.Int32Rect.Empty, pixels, count, stride);
            bool hasAlpha = DetectNativeTransparency(pixels, source.PixelWidth, source.PixelHeight, path);
            var detached = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, count, stride);
            detached.Freeze(); return new(detached, width, height, "Windows WIC", hasAlpha);
        }
        finally { Marshal.FreeHGlobal(pixels); }
    }
    private static bool DetectNativeTransparency(IntPtr pixels, int width, int height, string? path)
    {
        if (path != null)
        {
            string ext = Path.GetExtension(path);
            if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".jfif", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        int total = width * height;
        if (total <= 0) return false;
        int step = Math.Max(1, total / 32768);
        for (int p = 0; p < total; p += step)
        {
            if (Marshal.ReadByte(pixels, p * 4 + 3) < 250) return true;
        }
        int last = (total - 1) * 4 + 3;
        return last >= 3 && Marshal.ReadByte(pixels, last) < 250;
    }
    public void Dispose()
    {
        lock (_gate) { _disposed = true; Clear(); }
        _lifetime.Cancel();
        _fallback.Dispose();
    }
}

internal sealed class ImageTooLargeException : IOException
{ public ImageTooLargeException() : base("图片超过测试版的 2 亿像素上限") { } }
