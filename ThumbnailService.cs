using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace Qinglan;

public sealed record ThumbnailFrame(BitmapSource Bitmap, int Width, int Height, string Decoder);

// Native scaling for small gallery pictures; large previews retain their isolated decoder.
public sealed class ThumbnailService : IDisposable
{
    private readonly SemaphoreSlim _nativeSlot = new(Math.Clamp(Environment.ProcessorCount / 4, 2, 4));
    private readonly SemaphoreSlim _cacheSlots = new(4);
    private readonly ImageService _fallback = new(2);
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    internal int ActiveWorkerCount => _fallback.ActiveWorkerCount;
    internal Action? NativeDecoded { get; set; }
    private static readonly HashSet<string> FastFormats = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".jfif", ".png" };
    public async Task<ThumbnailFrame> LoadAsync(PhotoItem item, int size = 384, CancellationToken token = default)
    {
        if (size is < 32 or > 640) throw new ArgumentOutOfRangeException(nameof(size));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token); token = linked.Token;
        token.ThrowIfCancellationRequested(); ObjectDisposedException.ThrowIf(_disposed, this);
        string path = Path.Combine(AppPaths.Cache, AppPaths.Key(item, size) + ".png"), metadata = Path.ChangeExtension(path, ".json");
        if (File.Exists(path) && File.Exists(metadata))
        {
            await _cacheSlots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var cached = JsonSerializer.Deserialize<DecodeReply>(await File.ReadAllTextAsync(metadata, token).ConfigureAwait(false));
                if (cached?.Ok != true || cached.Width <= 0 || cached.Height <= 0 || (long)cached.Width * cached.Height > 200_000_000) throw new IOException("缩略缓存信息无效");
                var bitmap = await Task.Run(() => ImageService.LoadBitmap(path), token).ConfigureAwait(false);
                if (bitmap.PixelWidth > size || bitmap.PixelHeight > size) throw new IOException("缩略缓存尺寸异常");
                token.ThrowIfCancellationRequested(); return new(bitmap, cached.Width, cached.Height, "Disk cache");
            }
            catch (OperationCanceledException) { throw; }
            catch { try { File.Delete(path); File.Delete(metadata); } catch { } }
            finally { _cacheSlots.Release(); }
        }
        if (item.Length <= 32L * 1024 * 1024 && FastFormats.Contains(Path.GetExtension(item.Path)))
        {
            await _nativeSlot.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var native = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    // Only JPEG's native downsampling and PNG <=16 MP use this route.
                    var frame = PreviewService.LoadNative(item.Path, size, 16_000_000);
                    NativeDecoded?.Invoke();
                    token.ThrowIfCancellationRequested(); SaveCache(frame, path, metadata, token);
                    return new ThumbnailFrame(frame.Bitmap, frame.Width, frame.Height, "Windows WIC");
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested(); return native;
            }
            catch (OperationCanceledException) { throw; }
            catch (ImageTooLargeException) { throw; }
            catch { /* Keep unusual encodings and large PNGs in the bounded worker. */ }
            finally { _nativeSlot.Release(); }
        }
        var decoded = await _fallback.DecodeAsync(item, size, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!decoded.Ok || decoded.Output == null) throw new IOException(decoded.Error ?? "无法生成图片预览");
        var fallback = await Task.Run(() => ImageService.LoadBitmap(decoded.Output), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested(); return new(fallback, decoded.Width, decoded.Height, "Magick");
    }
    private static void SaveCache(PreviewFrame frame, string path, string metadata, CancellationToken token)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(frame.Bitmap));
            using (var file = File.Create(temp)) encoder.Save(file);
            token.ThrowIfCancellationRequested(); File.Move(temp, path, true);
            File.WriteAllText(metadata, JsonSerializer.Serialize(new DecodeReply(true, path, frame.Width, frame.Height, "Windows WIC")));
        }
        catch (OperationCanceledException) { throw; }
        catch { /* An unwritable cache must not prevent viewing. */ }
        finally { try { File.Delete(temp); } catch { } }
    }
    public void Dispose() { _disposed = true; _lifetime.Cancel(); _fallback.Dispose(); }
}
