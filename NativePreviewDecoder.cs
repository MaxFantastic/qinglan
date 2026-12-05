using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qinglan;

internal sealed record NativePreviewRequest(string Path, int Size);
internal sealed record NativePreviewWire(bool Ok, int Width = 0, int Height = 0, int PixelWidth = 0, int PixelHeight = 0, bool TooLarge = false, bool HasAlpha = false);

// One decode per process: WIC source/cache allocations cannot accumulate in the viewer.
public static class NativePreviewDecoder
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("QLVIEW1\n");
    public static int Run()
    {
        Console.InputEncoding = Encoding.UTF8;
        using var writer = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8, false);
        bool started = false;
        try
        {
            var request = JsonSerializer.Deserialize<NativePreviewRequest>(Console.ReadLine() ?? "") ?? throw new InvalidDataException();
            if (request.Size < 32 || request.Size > PreviewService.MaxLongEdge) throw new InvalidDataException();
            var frame = PreviewService.LoadNative(request.Path, request.Size);
            var bitmap = frame.Bitmap;
            Header(writer, new(true, frame.Width, frame.Height, bitmap.PixelWidth, bitmap.PixelHeight, HasAlpha: frame.HasAlpha)); started = true;
            int stride = checked(bitmap.PixelWidth * 4);
            var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * bitmap.PixelHeight));
            bitmap.CopyPixels(pixels, stride, 0); writer.Write(pixels); writer.Flush(); return 0;
        }
        catch (Exception ex)
        {
            if (!started) try { Header(writer, new(false, TooLarge: ex is ImageTooLargeException)); } catch { }
            return 1;
        }
    }
    private static void Header(BinaryWriter output, NativePreviewWire header)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(header); output.Write(Magic); output.Write(json.Length); output.Write(json); output.Flush();
    }
    public static async Task<PreviewFrame> LoadAsync(string path, int size, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var readToken = timeout.Token;
        using var process = new Process { StartInfo = new ProcessStartInfo(Environment.ProcessPath!, "--preview-worker") {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false)
        } };
        token.ThrowIfCancellationRequested();
        if (!process.Start()) throw new IOException("大图解码进程未启动");
        process.ErrorDataReceived += (_, _) => { }; process.BeginErrorReadLine();
        void Kill() { try { if (!process.HasExited) process.Kill(); } catch { } }
        using var cancellation = readToken.Register(Kill);
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new NativePreviewRequest(path, size))).ConfigureAwait(false); process.StandardInput.Close();
            var stream = process.StandardOutput.BaseStream; var magic = new byte[Magic.Length];
            await stream.ReadExactlyAsync(magic, readToken).ConfigureAwait(false); if (!magic.SequenceEqual(Magic)) throw new IOException("大图解码结果无效");
            var count = new byte[4]; await stream.ReadExactlyAsync(count, readToken).ConfigureAwait(false); int length = BitConverter.ToInt32(count);
            if (length is < 2 or > 2048) throw new IOException("大图信息长度无效");
            var json = new byte[length]; await stream.ReadExactlyAsync(json, readToken).ConfigureAwait(false);
            var header = JsonSerializer.Deserialize<NativePreviewWire>(json) ?? throw new IOException("大图信息为空");
            if (header.TooLarge) throw new ImageTooLargeException();
            if (!header.Ok || header.Width <= 0 || header.Height <= 0 || (long)header.Width * header.Height > 200_000_000 ||
                header.PixelWidth < 1 || header.PixelHeight < 1 || header.PixelWidth > PreviewService.MaxLongEdge || header.PixelHeight > PreviewService.MaxLongEdge)
                throw new IOException("正在改用其他方式读取图片");
            int stride = checked(header.PixelWidth * 4);
            var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * header.PixelHeight));
            await stream.ReadExactlyAsync(pixels, readToken).ConfigureAwait(false);
            await process.WaitForExitAsync(readToken).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("大图像素没有完整读取");
            readToken.ThrowIfCancellationRequested();
            var bitmap = BitmapSource.Create(header.PixelWidth, header.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, stride); bitmap.Freeze();
            return new(bitmap, header.Width, header.Height, "Windows WIC", header.HasAlpha);
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or IOException or InvalidOperationException)
        { throw new OperationCanceledException(token); }
        catch (OperationCanceledException) { throw new IOException("大图解码超时"); }
        finally { Kill(); }
    }
}
