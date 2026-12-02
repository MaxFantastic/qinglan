using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qinglan;

public sealed record AnimationClip(AnimationWire Info, BitmapSource[] Frames)
{
    public long Bytes => (long)Info.Width * Info.Height * 4 * Frames.Length;
}

public static class AnimationLoader
{
    public static async Task<AnimationClip?> LoadAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var probe = await Task.Run(() => AnimationProbe.Read(path), token).ConfigureAwait(false);
        if (probe == null) return null;
        _ = AnimationPlan.Create(probe);
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var readToken = timeout.Token;
        using var process = new Process { StartInfo = new ProcessStartInfo(Environment.ProcessPath!, "--animation-worker")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        } };
        using var scratch = new DecoderScratch(process.StartInfo);
        if (!process.Start()) throw new IOException("动图解码进程未能启动");
        process.ErrorDataReceived += (_, _) => { }; process.BeginErrorReadLine();
        void Kill() { try { if (!process.HasExited) process.Kill(true); } catch { } }
        using var cancellation = readToken.Register(Kill);
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(path)).ConfigureAwait(false); process.StandardInput.Close();
            var stream = process.StandardOutput.BaseStream;
            var magic = new byte[AnimationWorker.Magic.Length]; await stream.ReadExactlyAsync(magic, readToken).ConfigureAwait(false);
            if (!magic.SequenceEqual(AnimationWorker.Magic)) throw new IOException("动图解码结果无效");
            var count = new byte[4]; await stream.ReadExactlyAsync(count, readToken).ConfigureAwait(false); int length = BitConverter.ToInt32(count);
            if (length is < 2 or > 32768) throw new IOException("动图信息长度无效");
            var json = new byte[length]; await stream.ReadExactlyAsync(json, readToken).ConfigureAwait(false);
            var header = JsonSerializer.Deserialize<AnimationWire>(json) ?? throw new IOException("动图信息为空");
            if (!header.Ok) throw new IOException(header.Error ?? "动图暂时无法解码");
            if (!header.Animated) return null;
            if (header.Width is < 1 or > 2048 || header.Height is < 1 or > 2048 || header.OriginalWidth <= 0 || header.OriginalHeight <= 0 || (long)header.OriginalWidth * header.OriginalHeight > 32L * 1024 * 1024 ||
                header.Durations is not { Length: >= 2 and <= AnimationPlan.MaxFrames } || header.Durations.Any(d => d < 20 || d > 16_777_215) || header.TotalCycles is < 0 or > 65536)
                throw new IOException("动图信息超出播放范围");
            int frameBytes = checked(header.Width * header.Height * 4);
            if ((long)frameBytes * header.Durations.Length > AnimationPlan.MaxBytes) throw new IOException("动图缓存超出预算");
            var frames = new BitmapSource[header.Durations.Length];
            // Private, short-lived transfer storage; a shared pool can retain an entire large frame after playback.
            byte[] pixels = new byte[frameBytes];
            for (int i = 0; i < frames.Length; i++)
            {
                await stream.ReadExactlyAsync(pixels.AsMemory(0, frameBytes), readToken).ConfigureAwait(false);
                var bitmap = BitmapSource.Create(header.Width, header.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, header.Width * 4);
                bitmap.Freeze(); frames[i] = bitmap;
            }
            await process.WaitForExitAsync(readToken).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("动图帧未能完整读取，暂时保留首帧");
            return new(header, frames);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("动图解码超时，暂时保留首帧"); }
        catch (EndOfStreamException) { token.ThrowIfCancellationRequested(); throw new IOException("动图帧不完整或解码进程已恢复，暂时保留首帧"); }
        catch (Exception ex) when (token.IsCancellationRequested && (ex is IOException or InvalidOperationException)) { throw new OperationCanceledException(token); }
        finally { Kill(); }
    }
}
