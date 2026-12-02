using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Qinglan;

public sealed record AnimationPart(int X, int Y, int Width, int Height, int DurationMs, bool Blend = true, bool Dispose = false, long Offset = 0, int Length = 0);
public sealed record AnimationInfo(string Format, int Width, int Height, int TotalCycles, uint Background, AnimationPart[] Parts);
public sealed record AnimationPlan(int Width, int Height, long Bytes)
{
    public const int MaxFrames = 600;
    public const long MaxBytes = 48L * 1024 * 1024;
    public static AnimationPlan Create(AnimationInfo info)
    {
        if (info.Parts.Length is < 2 or > MaxFrames) throw new InvalidDataException("动图帧数超出测试版范围（2～600 帧）");
        long pixels = (long)info.Width * info.Height;
        if (info.Width <= 0 || info.Height <= 0 || pixels > 32L * 1024 * 1024) throw new InvalidDataException("动图画布超过测试版大小限制");
        if (info.Format == "GIF" && pixels * 4 * info.Parts.Length > 512L * 1024 * 1024)
            throw new InvalidDataException("此 GIF 的展开数据超过测试版预算，暂时只显示首帧");
        double scale = Math.Min(1, Math.Min(2048.0 / Math.Max(info.Width, info.Height), Math.Sqrt((double)MaxBytes / (pixels * 4 * info.Parts.Length))));
        int width = Math.Max(1, (int)Math.Floor(info.Width * scale));
        int height = Math.Max(1, (int)Math.Floor(info.Height * scale));
        long bytes = (long)width * height * 4 * info.Parts.Length;
        if (bytes > MaxBytes) throw new InvalidDataException("动图播放缓存超出预算");
        return new(width, height, bytes);
    }
}

public static class AnimationProbe
{
    public const long MaxFileBytes = 128L * 1024 * 1024;
    public static bool Candidate(string path) => Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase);
    public static AnimationInfo? Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxFileBytes) throw new InvalidDataException("动图文件超过测试版的 128 MiB 读取上限");
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);
        byte[] signature = Exact(reader, (int)Math.Min(12, stream.Length)); stream.Position = 0;
        try
        {
            if (signature.Length >= 6 && (Encoding.ASCII.GetString(signature, 0, 6) is "GIF87a" or "GIF89a")) return Gif(reader);
            if (signature.Length == 12 && Encoding.ASCII.GetString(signature, 0, 4) == "RIFF" && Encoding.ASCII.GetString(signature, 8, 4) == "WEBP") return WebP(reader);
            return null;
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("动图文件不完整", ex); }
    }
    private static byte[] Exact(BinaryReader reader, int count)
    { byte[] data = reader.ReadBytes(count); if (data.Length != count) throw new InvalidDataException("动图文件不完整"); return data; }
    private static void Skip(BinaryReader reader, long length)
    {
        var stream = reader.BaseStream;
        if (length < 0 || length > stream.Length - stream.Position) throw new InvalidDataException("动图数据长度无效");
        stream.Position += length;
    }
    private static byte[] SubBlocks(BinaryReader reader, bool keepFirst = false)
    {
        byte[] first = [];
        while (true)
        {
            int count = reader.ReadByte(); if (count == 0) return first;
            if (keepFirst && first.Length == 0) first = Exact(reader, count); else Skip(reader, count);
        }
    }
    internal static int Duration(int milliseconds) => milliseconds <= 0 ? 100 : Math.Max(20, milliseconds);
    private static AnimationInfo? Gif(BinaryReader reader)
    {
        Exact(reader, 6); int width = reader.ReadUInt16(), height = reader.ReadUInt16();
        int flags = reader.ReadByte(); reader.ReadByte(); reader.ReadByte();
        if ((flags & 0x80) != 0) Skip(reader, 3L << ((flags & 7) + 1));
        var parts = new List<AnimationPart>(); int cycles = 1, delay = 100;
        while (true)
        {
            int tag = reader.ReadByte(); if (tag == 0x3B) break;
            if (tag == 0x21)
            {
                int label = reader.ReadByte();
                if (label == 0xF9)
                {
                    if (reader.ReadByte() != 4) throw new InvalidDataException("GIF 帧控制块无效");
                    reader.ReadByte(); delay = Duration(reader.ReadUInt16() * 10); reader.ReadByte();
                    if (reader.ReadByte() != 0) throw new InvalidDataException("GIF 帧控制块不完整");
                }
                else if (label == 0xFF)
                {
                    var name = Encoding.ASCII.GetString(Exact(reader, reader.ReadByte()));
                    var data = SubBlocks(reader, true);
                    if ((name is "NETSCAPE2.0" or "ANIMEXTS1.0") && data.Length >= 3 && data[0] == 1)
                    {
                        int repeats = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(1));
                        cycles = repeats == 0 ? 0 : repeats + 1;
                    }
                }
                else { SubBlocks(reader); if (label == 0x01) delay = 100; }
                continue;
            }
            if (tag != 0x2C) throw new InvalidDataException("GIF 图像块无效");
            int x = reader.ReadUInt16(), y = reader.ReadUInt16(), w = reader.ReadUInt16(), h = reader.ReadUInt16();
            if (w <= 0 || h <= 0 || x + w > width || y + h > height) throw new InvalidDataException("GIF 帧超出画布范围");
            int local = reader.ReadByte(); if ((local & 0x80) != 0) Skip(reader, 3L << ((local & 7) + 1));
            reader.ReadByte(); SubBlocks(reader);
            parts.Add(new(x, y, w, h, delay)); delay = 100;
            if (parts.Count > AnimationPlan.MaxFrames) throw new InvalidDataException("动图超过测试版的 600 帧上限");
        }
        return parts.Count < 2 ? null : new("GIF", width, height, cycles, 0, parts.ToArray());
    }
    internal static int U24(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;
    private static AnimationInfo? WebP(BinaryReader reader)
    {
        Exact(reader, 4); long end = (long)reader.ReadUInt32() + 8; Exact(reader, 4);
        if (end > reader.BaseStream.Length || end < 12) throw new InvalidDataException("WebP 文件长度无效");
        int width = 0, height = 0, cycles = 1; uint background = 0; bool animated = false, hasAnim = false;
        var parts = new List<AnimationPart>();
        while (reader.BaseStream.Position < end)
        {
            if (end - reader.BaseStream.Position < 8) throw new InvalidDataException("WebP 数据块不完整");
            string tag = Encoding.ASCII.GetString(Exact(reader, 4)); uint length = reader.ReadUInt32();
            long position = reader.BaseStream.Position, next = position + length + (length & 1);
            if (next > end) throw new InvalidDataException("WebP 数据块长度无效");
            if (tag == "VP8X")
            {
                if (length < 10) throw new InvalidDataException("WebP 画布信息不完整");
                var data = Exact(reader, 10); animated = (data[0] & 2) != 0; width = U24(data.AsSpan(4)) + 1; height = U24(data.AsSpan(7)) + 1;
            }
            else if (tag == "ANIM")
            {
                if (length < 6) throw new InvalidDataException("WebP 动画信息不完整");
                background = reader.ReadUInt32(); cycles = reader.ReadUInt16(); hasAnim = true;
            }
            else if (tag == "ANMF")
            {
                if (length <= 16 || width <= 0 || height <= 0) throw new InvalidDataException("WebP 帧信息无效");
                var data = Exact(reader, 16); int x = U24(data) * 2, y = U24(data.AsSpan(3)) * 2, w = U24(data.AsSpan(6)) + 1, h = U24(data.AsSpan(9)) + 1;
                if ((long)x + w > width || (long)y + h > height) throw new InvalidDataException("WebP 帧超出画布范围");
                parts.Add(new(x, y, w, h, Duration(U24(data.AsSpan(12))), (data[15] & 2) == 0, (data[15] & 1) != 0, position + 16, checked((int)length - 16)));
                if (parts.Count > AnimationPlan.MaxFrames) throw new InvalidDataException("动图超过测试版的 600 帧上限");
            }
            reader.BaseStream.Position = next;
        }
        if (parts.Count < 2) return null;
        if (!animated || !hasAnim) throw new InvalidDataException("WebP 动画头不完整");
        return new("WEBP", width, height, cycles, background, parts.ToArray());
    }
}
