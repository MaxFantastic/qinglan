using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using ImageMagick;

namespace Qinglan;

public sealed record AnimationWire(bool Ok, bool Animated = false, string? Format = null, int Width = 0, int Height = 0,
    int OriginalWidth = 0, int OriginalHeight = 0, int[]? Durations = null, int TotalCycles = 1, string? Error = null);

public static class AnimationWorker
{
    internal static readonly byte[] Magic = Encoding.ASCII.GetBytes("QLANIM1\n");
    public static int Run()
    {
        Console.InputEncoding = Encoding.UTF8;
        using var output = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8, false);
        bool started = false;
        try
        {
            string path = JsonSerializer.Deserialize<string>(Console.ReadLine() ?? "") ?? throw new InvalidDataException();
            var info = AnimationProbe.Read(path);
            if (info == null) { Header(output, new(true)); return 0; }
            var plan = AnimationPlan.Create(info);
            ResourceLimits.Memory = 48UL * 1024 * 1024; ResourceLimits.Area = 8UL * 1024 * 1024;
            ResourceLimits.MaxMemoryRequest = 48UL * 1024 * 1024; ResourceLimits.Disk = 768UL * 1024 * 1024; ResourceLimits.Thread = 1;
            var header = new AnimationWire(true, true, info.Format, plan.Width, plan.Height, info.Width, info.Height, info.Parts.Select(p => p.DurationMs).ToArray(), info.TotalCycles);
            if (info.Format == "GIF")
            {
                using var frames = new MagickImageCollection(path);
                if (frames.Count != info.Parts.Length) throw new InvalidDataException("GIF 帧数不一致");
                frames.Coalesce();
                Header(output, header); started = true;
                foreach (var frame in frames)
                {
                    if (frame.Width != info.Width || frame.Height != info.Height) throw new InvalidDataException("GIF 合成画布不一致");
                    frame.Resize((uint)plan.Width, (uint)plan.Height); frame.ColorSpace = ColorSpace.sRGB; frame.Depth = 8;
                    var raw = frame.ToByteArray(MagickFormat.Bgra);
                    if (raw.Length != plan.Width * plan.Height * 4) throw new InvalidDataException("动图帧长度不一致");
                    FramePixels.Premultiply(raw); output.Write(raw);
                }
            }
            else
            {
                // Decode WebP subframes separately, so blend/replace/disposal are explicit
                // and the worker does not retain a collection of full source canvases.
                var canvas = new byte[checked(info.Width * info.Height * 4)];
                FramePixels.Fill(canvas, info.Width, 0, 0, info.Width, info.Height, info.Background);
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Header(output, header); started = true;
                foreach (var part in info.Parts)
                {
                    input.Position = part.Offset; var chunks = new byte[part.Length]; input.ReadExactly(chunks);
                    using var frame = new MagickImage(WebPFrame(chunks, part.Width, part.Height));
                    if (frame.Width != part.Width || frame.Height != part.Height) throw new InvalidDataException("WebP 子帧尺寸不一致");
                    frame.ColorSpace = ColorSpace.sRGB; frame.Depth = 8;
                    var raw = frame.ToByteArray(MagickFormat.Bgra); FramePixels.Premultiply(raw);
                    FramePixels.Composite(canvas, info.Width, raw, part);
                    output.Write(FramePixels.Resize(canvas, info.Width, info.Height, plan.Width, plan.Height));
                    if (part.Dispose) FramePixels.Fill(canvas, info.Width, part.X, part.Y, part.Width, part.Height, info.Background);
                }
            }
            output.Flush(); return 0;
        }
        catch (Exception ex)
        {
            if (!started)
            {
                string message = ex is InvalidDataException ? ex.Message : ex is MagickResourceLimitErrorException ? "动图解码所需资源超出测试版预算" : "动图文件损坏或暂时无法解码";
                try { Header(output, new(false, Error: message)); } catch { }
            }
            return 1;
        }
    }
    private static void Header(BinaryWriter output, AnimationWire header)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(header); output.Write(Magic); output.Write(json.Length); output.Write(json); output.Flush();
    }
    internal static byte[] WebPFrame(byte[] chunks, int width, int height)
    {
        bool alpha = false, hasImage = false;
        for (int offset = 0; offset < chunks.Length;)
        {
            if (chunks.Length - offset < 8) throw new InvalidDataException("WebP 子帧数据不完整");
            string tag = Encoding.ASCII.GetString(chunks, offset, 4); uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunks.AsSpan(offset + 4));
            long next = (long)offset + 8 + size + (size & 1);
            if (next > chunks.Length) throw new InvalidDataException("WebP 子帧数据长度无效");
            if (tag == "ALPH") alpha = true;
            if (tag is "VP8 " or "VP8L") hasImage = true;
            if (tag == "VP8L" && size >= 5) alpha |= (BinaryPrimitives.ReadUInt32LittleEndian(chunks.AsSpan(offset + 9)) & (1u << 28)) != 0;
            offset = (int)next;
        }
        if (!hasImage) throw new InvalidDataException("WebP 子帧没有图像数据");
        using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory, Encoding.ASCII, true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(checked((uint)(4 + 18 + chunks.Length))); writer.Write(Encoding.ASCII.GetBytes("WEBPVP8X")); writer.Write(10u);
        writer.Write((byte)(alpha ? 0x10 : 0)); writer.Write(new byte[3]); U24(writer, width - 1); U24(writer, height - 1); writer.Write(chunks);
        return memory.ToArray();
    }
    internal static void U24(BinaryWriter writer, int value)
    { writer.Write((byte)value); writer.Write((byte)(value >> 8)); writer.Write((byte)(value >> 16)); }
}

public static class FramePixels
{
    public static void Premultiply(byte[] pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        { int a = pixels[i + 3]; for (int c = 0; c < 3; c++) pixels[i + c] = (byte)((pixels[i + c] * a + 127) / 255); }
    }
    public static void Fill(byte[] canvas, int strideWidth, int x, int y, int width, int height, uint bgra)
    {
        int a = (int)(bgra >> 24); byte b = (byte)(((bgra & 255) * a + 127) / 255), g = (byte)((((bgra >> 8) & 255) * a + 127) / 255), r = (byte)((((bgra >> 16) & 255) * a + 127) / 255);
        for (int row = y; row < y + height; row++) for (int column = x; column < x + width; column++)
        { int i = (row * strideWidth + column) * 4; canvas[i] = b; canvas[i + 1] = g; canvas[i + 2] = r; canvas[i + 3] = (byte)a; }
    }
    public static void Composite(byte[] canvas, int width, byte[] source, AnimationPart part)
    {
        if (source.Length != checked(part.Width * part.Height * 4)) throw new InvalidDataException("动图子帧长度无效");
        for (int y = 0; y < part.Height; y++) for (int x = 0; x < part.Width; x++)
        {
            int s = (y * part.Width + x) * 4, d = ((part.Y + y) * width + part.X + x) * 4;
            int inverse = part.Blend ? 255 - source[s + 3] : 0;
            for (int c = 0; c < 4; c++) canvas[d + c] = (byte)Math.Min(255, source[s + c] + (canvas[d + c] * inverse + 127) / 255);
        }
    }
    public static byte[] Resize(byte[] source, int width, int height, int targetWidth, int targetHeight)
    {
        if (width == targetWidth && height == targetHeight) return source;
        var result = new byte[checked(targetWidth * targetHeight * 4)];
        for (int y = 0; y < targetHeight; y++)
        {
            double sy = Math.Clamp((y + .5) * height / targetHeight - .5, 0, height - 1); int y0 = (int)sy, y1 = Math.Min(y0 + 1, height - 1); double fy = sy - y0;
            for (int x = 0; x < targetWidth; x++)
            {
                double sx = Math.Clamp((x + .5) * width / targetWidth - .5, 0, width - 1); int x0 = (int)sx, x1 = Math.Min(x0 + 1, width - 1); double fx = sx - x0;
                int a = (y0 * width + x0) * 4, b = (y0 * width + x1) * 4, c = (y1 * width + x0) * 4, d = (y1 * width + x1) * 4, target = (y * targetWidth + x) * 4;
                for (int channel = 0; channel < 4; channel++) result[target + channel] = (byte)Math.Clamp((int)Math.Round((source[a + channel] * (1 - fx) + source[b + channel] * fx) * (1 - fy) + (source[c + channel] * (1 - fx) + source[d + channel] * fx) * fy), 0, 255);
            }
        }
        return result;
    }
}
