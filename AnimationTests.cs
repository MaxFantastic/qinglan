using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using ImageMagick.Drawing;

namespace Qinglan;

public static class AnimationTests
{
    public static async Task<int> Run(string output)
    {
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(Path.GetFullPath(output), "data"));
        var results = new List<object>(); bool allPassed = true;
        void Check(string test, bool passed, object? details = null) { results.Add(new { test, passed, details }); allPassed &= passed; }
        async Task Case(string test, Func<Task> work)
        { try { await work(); } catch (Exception ex) { results.Add(new { test, passed = false, error = ex.ToString() }); allPassed = false; } }
        string gif = Path.Combine(output, "局部 透明.gif"), webp = Path.Combine(output, "混合 透明.webp");
        CreatePartialGif(gif); CreatePartialWebP(webp);
        AnimationClip? gifClip = null, webpClip = null;
        await Case("gif-disposal", async () =>
        {
            var watch = Stopwatch.StartNew(); gifClip = await AnimationLoader.LoadAsync(gif);
            Check("gif-reads-all-frames-with-unequal-delays", gifClip is { Frames.Length: 4 } && gifClip.Info.Durations!.SequenceEqual(new[] { 50, 170, 90, 120 }), new { elapsedMs = watch.ElapsedMilliseconds });
            Check("gif-transparent-canvas", Match(gifClip!, 0, 60, 50, 0, 0, 0, 0) && Match(gifClip!, 0, 12, 12, 255, 0, 0, 255));
            Check("gif-local-frame-position", Match(gifClip!, 1, 24, 24, 0, 0, 255, 255) && Match(gifClip!, 1, 12, 12, 255, 0, 0, 255));
            Check("gif-dispose-background-clears-previous-rectangle", Match(gifClip!, 2, 24, 24, 0, 0, 0, 0) && Match(gifClip!, 2, 68, 36, 0, 255, 0, 255));
            Check("gif-dispose-previous-restores-canvas", Match(gifClip!, 3, 68, 36, 0, 0, 0, 0) && Match(gifClip!, 3, 8, 8, 255, 255, 0, 255));
            Check("gif-loop-zero-infinite", gifClip!.Info.TotalCycles == 0);
            byte[] bytes = File.ReadAllBytes(gif); int loop = Find(bytes, Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            if (loop < 0) throw new Exception("GIF fixture has no loop block");
            bytes[loop + 13] = 2; bytes[loop + 14] = 0;
            string finite = Path.Combine(output, "有限循环.gif"); File.WriteAllBytes(finite, bytes);
            Check("gif-finite-repeat-count-includes-first-cycle", AnimationProbe.Read(finite)!.TotalCycles == 3);
            byte[] noLoop = bytes.Take(loop - 3).Concat(bytes.Skip(loop - 3 + 19)).ToArray();
            string once = Path.Combine(output, "只播放一次.gif"); File.WriteAllBytes(once, noLoop);
            Check("gif-missing-loop-extension-plays-once", AnimationProbe.Read(once)!.TotalCycles == 1);
            using var unlocked = new FileStream(gif, FileMode.Open, FileAccess.Read, FileShare.None);
            Check("animated-source-released-after-decode", unlocked.Length > 0);
        });
        await Case("webp-blending", async () =>
        {
            var watch = Stopwatch.StartNew(); webpClip = await AnimationLoader.LoadAsync(webp);
            Check("webp-reads-millisecond-timing-and-finite-loops", webpClip is { Frames.Length: 4 } && webpClip.Info.Durations!.SequenceEqual(new[] { 80, 130, 210, 70 }) && webpClip.Info.TotalCycles == 2, new { elapsedMs = watch.ElapsedMilliseconds });
            Check("webp-alpha-over-blends-with-existing-canvas", Match(webpClip!, 1, 24, 24, 127, 0, 128, 255));
            Check("webp-disposal-clears-only-frame-rectangle", Match(webpClip!, 2, 24, 24, 0, 0, 0, 0) && Match(webpClip!, 2, 4, 40, 255, 0, 0, 255) && Match(webpClip!, 2, 48, 24, 0, 255, 0, 255));
            Check("webp-no-blend-replaces-alpha-instead-of-ghosting", Match(webpClip!, 3, 8, 8, 128, 128, 0, 128));
            Check("animation-frames-frozen-and-memory-budgeted", webpClip!.Frames.All(f => f.IsFrozen) && webpClip.Bytes <= AnimationPlan.MaxBytes);
            string shortDelay = Path.Combine(output, "短延迟.webp"); CreatePartialWebP(shortDelay, new[] { 0, 7, 200, 600 });
            Check("zero-duration-and-tiny-delay-normalization", AnimationProbe.Read(shortDelay)!.Parts.Select(p => p.DurationMs).SequenceEqual(new[] { 100, 20, 200, 600 }));
        });
        await Case("static-and-invalid", async () =>
        {
            string stillGif = Path.Combine(output, "静态.gif"), stillWebP = Path.Combine(output, "静态.webp");
            using (var image = new MagickImage(MagickColors.Coral, 120, 80)) { image.Write(stillGif); image.Write(stillWebP); }
            Check("static-gif-and-webp-remain-static", await AnimationLoader.LoadAsync(stillGif) == null && await AnimationLoader.LoadAsync(stillWebP) == null);
            string broken = Path.Combine(output, "损坏.gif"); File.WriteAllText(broken, "GIF89a incomplete"); bool rejected = false;
            try { await AnimationLoader.LoadAsync(broken); } catch (Exception ex) when (ex is IOException or InvalidDataException) { rejected = true; }
            Check("broken-animation-fails-without-poisoning-next-open", rejected && (await AnimationLoader.LoadAsync(webp))!.Frames.Length == 4);
            using var canceled = new CancellationTokenSource(); canceled.Cancel(); bool stopped = false;
            try { await AnimationLoader.LoadAsync(gif, canceled.Token); } catch (OperationCanceledException) { stopped = true; }
            Check("canceled-animation-never-published", stopped);
            using var during = new CancellationTokenSource(); var work = AnimationLoader.LoadAsync(gif, during.Token); during.CancelAfter(10); stopped = false;
            try { await work; } catch (OperationCanceledException) { stopped = true; }
            Check("cancel-during-worker-start-or-read", stopped);
        });
        await Case("bounds", () =>
        {
            var parts = Enumerable.Repeat(new AnimationPart(0, 0, 2048, 2048, 100), 300).ToArray();
            var plan = AnimationPlan.Create(new("WEBP", 2048, 2048, 0, 0, parts));
            Check("animation-adaptive-resolution-stays-under-budget", plan.Bytes <= AnimationPlan.MaxBytes && plan.Width < 2048 && plan.Width == plan.Height);
            bool rejected = false; try { AnimationPlan.Create(new("GIF", 2048, 2048, 0, 0, parts)); } catch (InvalidDataException) { rejected = true; }
            Check("oversized-gif-coalescing-rejected-before-pixel-read", rejected);
            rejected = false; try { AnimationPlan.Create(new("WEBP", 40000, 40000, 0, 0, parts.Take(2).ToArray())); } catch (InvalidDataException) { rejected = true; }
            Check("oversized-animation-canvas-rejected", rejected);
            string many = Path.Combine(output, "过多帧.gif");
            using (var images = new MagickImageCollection()) { for (int i = 0; i <= AnimationPlan.MaxFrames; i++) { var image = new MagickImage(i % 2 == 0 ? MagickColors.Red : MagickColors.Blue, 1, 1) { AnimationDelay = 2 }; images.Add(image); } images.Write(many); }
            rejected = false; try { AnimationProbe.Read(many); } catch (InvalidDataException) { rejected = true; }
            Check("encoded-frame-limit-checked-before-decode", rejected);
            return Task.CompletedTask;
        });
        await Case("timelines", () =>
        {
            var finite = new AnimationTimeline([100, 200, 50], 2); finite.Play(0);
            bool boundary = finite.Position(99).Frame == 0 && finite.Position(100).Frame == 1 && finite.Position(349).Frame == 2 && finite.Position(350) is { Frame: 0, Cycle: 1 };
            Check("variable-frame-timing-and-loop-boundaries", boundary);
            var end = finite.Position(700); Check("finite-animation-stops-on-last-frame", end.Complete && end.Frame == 2 && !finite.IsPlaying);
            finite.Play(900); Check("completed-animation-can-replay", finite.Position(900).Frame == 0 && finite.IsPlaying);
            var clock = new AnimationTimeline([100, 100], 0); clock.Play(0); clock.Pause(70);
            Check("pause-excludes-wall-clock-time", Math.Abs(clock.Position(10000).CycleMs - 70) < .01);
            clock.Play(10000); clock.Position(10050); clock.SetSpeed(2, 10050);
            Check("speed-change-does-not-reset-playhead", clock.Position(10090) is { Frame: 0, Cycle: 1 });
            clock.Seek(1, 11000); Check("frame-seek-pauses-and-selects-exact-frame", !clock.IsPlaying && clock.Position(20000).Frame == 1);
            clock.Play(20000); clock.Position(1_000_000); Check("long-tick-skips-to-current-frame-without-drift", clock.Position(1_000_000).Frame is >= 0 and <= 1 && clock.IsPlaying);
            return Task.CompletedTask;
        });
        if (gifClip != null) await Case("view-preservation", () =>
        {
            bool passed = false; Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var view = new ZoomImageView(); view.Measure(new Size(1000, 700)); view.Arrange(new Rect(0, 0, 1000, 700));
                    view.SetImage(gifClip.Frames[0], gifClip.Info.OriginalWidth, gifClip.Info.OriginalHeight); view.Rotate(); view.Zoom(1.25);
                    double scale = view.ZoomPercent; int turn = view.Rotation; var pan = view.PanOffset;
                    view.SetAnimationFrame(gifClip.Frames[1]);
                    passed = scale == view.ZoomPercent && turn == view.Rotation && pan == view.PanOffset && view.CurrentImage == gifClip.Frames[1];
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
            Check("animation-frame-updates-preserve-zoom-pan-and-rotation", passed, failure?.ToString()); return Task.CompletedTask;
        });
        File.WriteAllText(Path.Combine(output, "animation-test-report.json"), JsonSerializer.Serialize(new { version = "0.5.1", allPassed, tests = results }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
    private static bool Match(AnimationClip clip, int frame, int x, int y, byte r, byte g, byte b, byte a)
    {
        var bytes = new byte[4]; clip.Frames[frame].CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
        return bytes.Zip(new[] { b, g, r, a }).All(p => Math.Abs(p.First - p.Second) <= 3);
    }
    public static async Task<int> Compatibility(string folder, string output)
    {
        Directory.CreateDirectory(output); var results = new List<object>(); bool passed = true;
        foreach (string path in Directory.EnumerateFiles(folder).Where(AnimationProbe.Candidate))
        {
            try
            {
                var timer = Stopwatch.StartNew(); var clip = await AnimationLoader.LoadAsync(path);
                using var metadata = new MagickImageCollection(); metadata.Ping(path);
                var signatures = new HashSet<string>();
                if (clip != null) foreach (var frame in clip.Frames)
                {
                    var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4]; frame.CopyPixels(pixels, frame.PixelWidth * 4, 0);
                    signatures.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels)));
                }
                bool ok = clip != null && clip.Frames.Length == metadata.Count && signatures.Count > 1 && clip.Bytes <= AnimationPlan.MaxBytes;
                passed &= ok; results.Add(new { file = Path.GetFileName(path), passed = ok, frames = clip?.Frames.Length, distinctFrames = signatures.Count, elapsedMs = timer.ElapsedMilliseconds, bytes = clip?.Bytes });
            }
            catch (Exception ex) { passed = false; results.Add(new { file = Path.GetFileName(path), passed = false, error = ex.Message }); }
        }
        passed &= results.Count >= 2;
        File.WriteAllText(Path.Combine(output, "animation-compatibility-report.json"), JsonSerializer.Serialize(new { version = "0.5.1", allPassed = passed, tests = results }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;
    }
    private static int Find(byte[] data, byte[] sequence)
    { for (int i = 0; i <= data.Length - sequence.Length; i++) if (data.AsSpan(i, sequence.Length).SequenceEqual(sequence)) return i; return -1; }
    private static MagickImage Patch(uint width, uint height, MagickColor color)
    {
        var image = new MagickImage(MagickColors.Transparent, width, height) { BackgroundColor = MagickColors.Transparent };
        new Drawables().FillColor(color).StrokeColor(color).Rectangle(1, 1, width - 2, height - 2).Draw(image); return image;
    }
    public static void CreatePartialGif(string path)
    {
        using var images = new MagickImageCollection();
        var first = new MagickImage(MagickColors.Transparent, 96, 64) { BackgroundColor = MagickColors.Transparent, AnimationIterations = 0, GifDisposeMethod = GifDisposeMethod.None };
        new Drawables().FillColor(MagickColors.Red).StrokeColor(MagickColors.Red).Rectangle(8, 8, 23, 23).Draw(first); images.Add(first);
        var blue = Patch(32, 32, MagickColors.Blue); blue.Page = new MagickGeometry(16, 16, 96, 64); blue.GifDisposeMethod = GifDisposeMethod.Background; images.Add(blue);
        var green = Patch(16, 16, MagickColors.Lime); green.Page = new MagickGeometry(64, 32, 96, 64); green.GifDisposeMethod = GifDisposeMethod.Previous; images.Add(green);
        var yellow = Patch(16, 16, MagickColors.Yellow); yellow.Page = new MagickGeometry(0, 0, 96, 64); yellow.GifDisposeMethod = GifDisposeMethod.None; images.Add(yellow);
        uint[] durations = [5, 17, 9, 12]; for (int i = 0; i < images.Count; i++) { images[i].AnimationTicksPerSecond = 100; images[i].AnimationDelay = durations[i]; }
        images.Write(path, MagickFormat.Gif);
    }
    public static void CreatePartialWebP(string path, int[]? durations = null)
    {
        durations ??= [80, 130, 210, 70];
        var colors = new[] { MagickColors.Red, new MagickColor(0, 0, 255, 128), MagickColors.Lime, new MagickColor(255, 255, 0, 128) };
        var parts = new[] { new AnimationPart(0, 0, 64, 48, durations[0], false), new AnimationPart(16, 16, 16, 16, durations[1], true, true), new AnimationPart(40, 16, 16, 16, durations[2], false), new AnimationPart(0, 0, 16, 16, durations[3], false) };
        var data = new List<(AnimationPart Part, byte[] Chunks)>();
        for (int i = 0; i < parts.Length; i++)
        { using var image = new MagickImage(colors[i], (uint)parts[i].Width, (uint)parts[i].Height); data.Add((parts[i], WebPChunks(image))); }
        WriteWebP(path, 64, 48, 2, data);
    }
    private static byte[] WebPChunks(MagickImage image)
    {
        image.Settings.SetDefine(MagickFormat.WebP, "lossless", true); image.Quality = 100;
        byte[] encoded = image.ToByteArray(MagickFormat.WebP); using var output = new MemoryStream();
        for (int offset = 12; offset < encoded.Length;)
        {
            string tag = Encoding.ASCII.GetString(encoded, offset, 4); uint size = BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(offset + 4)); int bytes = checked(8 + (int)size + ((int)size & 1));
            if (tag is "VP8 " or "VP8L" or "ALPH") output.Write(encoded, offset, bytes); offset += bytes;
        }
        return output.ToArray();
    }
    private static void Chunk(BinaryWriter output, string tag, byte[] bytes)
    { output.Write(Encoding.ASCII.GetBytes(tag)); output.Write((uint)bytes.Length); output.Write(bytes); if ((bytes.Length & 1) != 0) output.Write((byte)0); }
    private static void WriteWebP(string path, int width, int height, ushort loops, List<(AnimationPart Part, byte[] Chunks)> frames)
    {
        using var memory = new MemoryStream(); using var writer = new BinaryWriter(memory, Encoding.ASCII, true);
        writer.Write(Encoding.ASCII.GetBytes("WEBP"));
        using (var header = new MemoryStream()) { using var h = new BinaryWriter(header); h.Write((byte)0x12); h.Write(new byte[3]); AnimationWorker.U24(h, width - 1); AnimationWorker.U24(h, height - 1); Chunk(writer, "VP8X", header.ToArray()); }
        using (var header = new MemoryStream()) { using var h = new BinaryWriter(header); h.Write(0u); h.Write(loops); Chunk(writer, "ANIM", header.ToArray()); }
        foreach (var frame in frames)
        {
            using var payload = new MemoryStream(); using var p = new BinaryWriter(payload); var f = frame.Part;
            AnimationWorker.U24(p, f.X / 2); AnimationWorker.U24(p, f.Y / 2); AnimationWorker.U24(p, f.Width - 1); AnimationWorker.U24(p, f.Height - 1); AnimationWorker.U24(p, f.DurationMs);
            p.Write((byte)((f.Blend ? 0 : 2) | (f.Dispose ? 1 : 0))); p.Write(frame.Chunks); Chunk(writer, "ANMF", payload.ToArray());
        }
        using var file = new BinaryWriter(File.Create(path)); file.Write(Encoding.ASCII.GetBytes("RIFF")); file.Write((uint)memory.Length); file.Write(memory.ToArray());
    }
    public static int MakeSamples(string folder)
    {
        Directory.CreateDirectory(folder); using var gifs = new MagickImageCollection(); var webps = new List<(AnimationPart, byte[])>();
        const int width = 640, height = 360, count = 36;
        for (int i = 0; i < count; i++)
        {
            double angle = i * Math.PI * 2 / count, x = width / 2 + 220 * Math.Cos(angle), y = height / 2 + 105 * Math.Sin(angle);
            var image = new MagickImage(new MagickColor("#182338"), width, height) { AnimationDelay = 5, AnimationIterations = 0, AnimationTicksPerSecond = 100, GifDisposeMethod = GifDisposeMethod.None };
            new Drawables().StrokeColor(new MagickColor("#43526B")).StrokeWidth(2).FillColor(MagickColors.None).Ellipse(width / 2, height / 2, 220, 105, 0, 360)
                .StrokeColor(MagickColors.None).FillColor(new MagickColor("#6ED7CF")).Circle(width / 2, height / 2, width / 2 + 54, height / 2)
                .FillColor(new MagickColor("#FFE1A3")).Circle(x, y, x + 20, y).Draw(image); gifs.Add(image);
            using var transparent = new MagickImage(MagickColors.Transparent, width, height);
            new Drawables().FillColor(new MagickColor(104, 210, 225, 100)).StrokeColor(MagickColors.None).Circle(width / 2, height / 2, width / 2 + 100, height / 2)
                .FillColor(new MagickColor("#A4F2BF")).RoundRectangle(x - 27, y - 27, x + 27, y + 27, 12, 12).Draw(transparent);
            webps.Add((new(0, 0, width, height, 50, false), WebPChunks(transparent)));
        }
        gifs.Write(Path.Combine(folder, "01_轨道循环.gif")); WriteWebP(Path.Combine(folder, "02_透明轨道.webp"), width, height, 0, webps);
        CreatePartialWebP(Path.Combine(folder, "03_有限循环与叠加.webp"), [300, 400, 500, 300]);
        using var still = new MagickImage(new MagickColor("#6ED7CF"), width, height); still.Write(Path.Combine(folder, "04_静态对照.png"));
        return 0;
    }
}
