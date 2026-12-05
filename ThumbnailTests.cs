using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Media;
using ImageMagick;
using ImageMagick.Drawing;

namespace Qinglan;

public static class ThumbnailTests
{
    public static async Task<int> Run(string folder)
    {
        Directory.CreateDirectory(folder); Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(Path.GetFullPath(folder), "data"));
        var results = new List<object>(); bool allPassed = true;
        void Check(string test, bool passed) { allPassed &= passed; results.Add(new { test, passed }); }
        try
        {
            using var service = new ThumbnailService(); using var reference = new ImageService();
            for (int orientation = 1; orientation <= 8; orientation++)
            {
                string path = Path.Combine(folder, "方向 " + orientation + ".jpg");
                using (var image = new MagickImage(MagickColors.Black, 128, 96))
                {
                    new Drawables().FillColor(MagickColors.Red).Rectangle(0, 0, 63, 47).FillColor(MagickColors.Lime).Rectangle(64, 0, 127, 47)
                        .FillColor(MagickColors.Blue).Rectangle(0, 48, 63, 95).FillColor(MagickColors.Yellow).Rectangle(64, 48, 127, 95).Draw(image);
                    var exif = new ExifProfile(); exif.SetValue(ExifTag.Orientation, (ushort)orientation); image.SetProfile(exif);
                    image.Orientation = (OrientationType)orientation; image.Quality = 100; image.Write(path);
                }
                var item = PhotoItem.FromFile(path); var frame = await service.LoadAsync(item);
                var reply = await reference.DecodeAsync(item, 640); var expected = ImageService.LoadBitmap(reply.Output!);
                bool ok = frame.Width == reply.Width && frame.Height == reply.Height && frame.Bitmap.IsFrozen && frame.Decoder == "Windows WIC";
                foreach (double x in new[] { .25, .75 }) foreach (double y in new[] { .25, .75 }) ok &= Pixel(frame.Bitmap, x, y).Zip(Pixel(expected, x, y)).All(p => Math.Abs(p.First - p.Second) <= 8);
                Check("thumbnail-exif-orientation-" + orientation, ok);
            }
            string png = Path.Combine(folder, "半透明.png");
            using (var image = new MagickImage(new MagickColor(240, 20, 50, 128), 120, 80)) image.Write(png);
            var pngItem = PhotoItem.FromFile(png); var transparent = await service.LoadAsync(pngItem); var alpha = Pixel(transparent.Bitmap, .5, .5);
            Check("native-thumbnail-preserves-premultiplied-alpha", alpha[3] is >= 126 and <= 130 && alpha[2] is >= 118 and <= 122);
            var warm = await service.LoadAsync(pngItem);
            Check("warm-disk-thumbnail-has-identical-pixels", warm.Decoder == "Disk cache" && Pixel(warm.Bitmap, .5, .5).SequenceEqual(alpha));
            using (var unlocked = new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.None)) Check("thumbnail-source-file-is-released", unlocked.Length > 0);
            File.WriteAllText(Path.Combine(AppPaths.Cache, AppPaths.Key(pngItem, 384) + ".png"), "broken");
            var rebuilt = await service.LoadAsync(pngItem);
            Check("corrupt-png-cache-is-regenerated", rebuilt.Decoder == "Windows WIC" && Pixel(rebuilt.Bitmap, .5, .5).SequenceEqual(alpha));
            string webp = Path.Combine(folder, "备用.webp"); using (var image = new MagickImage(MagickColors.Coral, 240, 160)) image.Write(webp);
            var webpItem = PhotoItem.FromFile(webp); var fallback = await service.LoadAsync(webpItem);
            Check("uncommon-format-uses-independent-fallback", fallback.Decoder == "Magick" && fallback.Width == 240 && fallback.Bitmap.IsFrozen);
            File.WriteAllText(Path.Combine(AppPaths.Cache, AppPaths.Key(webpItem, 384) + ".png"), "broken");
            Check("fallback-regenerates-corrupt-disk-cache", (await service.LoadAsync(webpItem)).Width == 240);
            string broken = Path.Combine(folder, "损坏.jpg"); File.WriteAllText(broken, "broken"); bool failed = false;
            try { await service.LoadAsync(PhotoItem.FromFile(broken)); } catch (IOException) { failed = true; }
            Check("bad-file-does-not-poison-next-thumbnail", failed && (await service.LoadAsync(pngItem)).Width == 120);
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel(); bool stopped = false; try { await service.LoadAsync(pngItem, token: canceled.Token); } catch (OperationCanceledException) { stopped = true; }
                Check("pre-canceled-request-does-not-publish", stopped);
            }
            string big = Path.Combine(folder, "2400万.jpg"); using (var image = new MagickImage(MagickColors.LightSkyBlue, 6000, 4000)) image.Write(big);
            var bigItem = PhotoItem.FromFile(big); var scaled = await service.LoadAsync(bigItem, 640);
            Check("large-jpeg-thumbnail-is-scaled-and-frozen", scaled.Width == 6000 && scaled.Height == 4000 && scaled.Bitmap.PixelWidth == 640 && scaled.Bitmap.IsFrozen);
            string largePng = Path.Combine(folder, "受限大PNG.png"); using (var image = new MagickImage(MagickColors.Teal, 4200, 4000)) image.Write(largePng);
            var limited = await service.LoadAsync(PhotoItem.FromFile(largePng));
            Check("png-over-16mp-stays-in-bounded-worker", limited.Decoder == "Magick" && limited.Width == 4200 && limited.Height == 4000 && limited.Bitmap.PixelWidth == 384);
            using (var transient = new ThumbnailService())
            using (var cancel = new CancellationTokenSource())
            {
                transient.NativeDecoded = cancel.Cancel;
                bool stopped = false; try { await transient.LoadAsync(bigItem, 384, cancel.Token); } catch (OperationCanceledException) { stopped = true; }
                await Task.Delay(200); Check("canceled-native-thumbnail-is-not-published", stopped && transient.ActiveWorkerCount == 0);
            }
            var disposing = new ThumbnailService();
            var waiting = Enumerable.Range(0, 8).Select(_ => disposing.LoadAsync(bigItem, 320)).ToArray(); disposing.Dispose();
            try { await Task.WhenAll(waiting); } catch (OperationCanceledException) { } catch (ObjectDisposedException) { }
            Check("dispose-unblocks-queued-thumbnail-requests", waiting.All(t => t.IsCompleted && !t.IsCompletedSuccessfully));
            await Task.Delay(1800); Check("all-thumbnail-workers-exit-when-idle", service.ActiveWorkerCount == 0);
            Check("warm-cache-remains-usable-without-workers", (await service.LoadAsync(pngItem)).Decoder == "Disk cache" && service.ActiveWorkerCount == 0);
            var a = new PhotoItem { Path = "A" }; var b = new PhotoItem { Path = "B" }; var c = new PhotoItem { Path = "C" }; var d = new PhotoItem { Path = "D" };
            var work = new ThumbnailWorkSet(); using var root = new CancellationTokenSource();
            var first = work.Update([a, b, c], 1, 384, root.Token);
            Check("reflow-keeps-pending-visible-thumbnails", work.Update([c, a, b], 1, 384, root.Token).Count == 0 && first.All(j => !j.Token.IsCancellationRequested));
            var added = work.Update([a, c, d], 1, 384, root.Token);
            Check("scroll-only-cancels-obsolete-thumbnail", added.Count == 1 && added[0].Item == d && first[1].Token.IsCancellationRequested && !first[0].Token.IsCancellationRequested && !first[2].Token.IsCancellationRequested);
            work.Clear(); foreach (var job in first.Concat(added)) work.Complete(job);
            var oldJob = work.Update([a], 1, 384, root.Token)[0]; var replacement = work.Update([a], 2, 384, root.Token)[0];
            bool oldCanceled = oldJob.Token.IsCancellationRequested; bool removedOld = work.Complete(oldJob);
            Check("old-folder-completion-cannot-remove-new-job", oldCanceled && !removedOld && work.Update([a], 2, 384, root.Token).Count == 0 && !replacement.Token.IsCancellationRequested);
            var larger = work.Update([a], 2, 640, root.Token)[0]; bool replaced = replacement.Token.IsCancellationRequested;
            work.Complete(replacement); Check("larger-thumbnail-replaces-only-its-own-pending-job", replaced && larger.Edge == 640 && !larger.Token.IsCancellationRequested);
            root.Cancel(); Check("folder-token-cancels-pending-thumbnail", larger.Token.IsCancellationRequested); work.Complete(larger);
            var entries = new[] { new WallEntry(a, 1, new Rect(0, 60, 100, 30), 0), new WallEntry(b, 2, new Rect(0, 100, 100, 90), 0), new WallEntry(c, 3, new Rect(0, 200, 100, 90), 0), new WallEntry(d, 4, new Rect(0, 301, 100, 30), 0) };
            Check("visible-tiles-run-before-offscreen-prefetch", ThumbnailWorkSet.Prioritize(entries, 100, 200).Select(e => e.Index).SequenceEqual(new[] { 2, 3, 4, 1 }));
        }
        catch (Exception ex) { allPassed = false; results.Add(new { test = "thumbnail-suite", passed = false, error = ex.ToString() }); }
        File.WriteAllText(Path.Combine(folder, "thumbnail-test-report.json"), JsonSerializer.Serialize(new { version = "0.7.0", allPassed, tests = results }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
    private static byte[] Pixel(BitmapSource bitmap, double x, double y)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0); var pixels = new byte[4];
        converted.CopyPixels(new Int32Rect((int)(x * bitmap.PixelWidth), (int)(y * bitmap.PixelHeight), 1, 1), pixels, 4, 0); return pixels;
    }
    public static async Task<int> Benchmark(string folder, string output)
    {
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(Path.GetFullPath(output), "data-" + DateTime.Now.Ticks));
        var items = Directory.EnumerateFiles(folder).Where(p => PhotoItem.Extensions.Contains(Path.GetExtension(p)))
            .OrderBy(p => Path.GetFileName(p)!, NaturalSort.Instance).Take(16).Select(PhotoItem.FromFile).ToArray();
        if (items.Length == 0) return 2;
        using var monitorStop = new CancellationTokenSource(); long peakPrivate = 0, peakWorking = 0; int peakWorkers = 0;
        (long Private, long Working, int Workers) Sample()
        {
            long bytes = 0, working = 0; int workers = 0;
            foreach (var process in Process.GetProcessesByName("Qinglan"))
            {
                using (process) try
                {
                    if (!string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                    process.Refresh(); bytes += process.PrivateMemorySize64; working += process.WorkingSet64; if (process.Id != Environment.ProcessId) workers++;
                }
                catch { }
            }
            peakPrivate = Math.Max(peakPrivate, bytes); peakWorking = Math.Max(peakWorking, working); peakWorkers = Math.Max(peakWorkers, workers);
            return (bytes, working, workers);
        }
        var monitor = Task.Run(async () => { while (!monitorStop.IsCancellationRequested) { Sample(); try { await Task.Delay(20, monitorStop.Token); } catch (OperationCanceledException) { } } });
        bool allPassed = true;
        try
        {
            using var service = new ThumbnailService(); var cache = new BitmapLru();
            var passes = new List<object>();
            for (int pass = 0; pass < 2; pass++)
            {
                var rows = new ConcurrentQueue<(int Index, double Ms, int W, int H)>(); var watch = Stopwatch.StartNew();
                await Task.WhenAll(items.Select(async (item, index) =>
                {
                    var reply = await service.LoadAsync(item, 384);
                    var bitmap = reply.Bitmap;
                    lock (cache) cache.Put(item.Path, bitmap);
                    rows.Enqueue((index + 1, watch.Elapsed.TotalMilliseconds, bitmap.PixelWidth, bitmap.PixelHeight));
                }));
                var ordered = rows.OrderBy(r => r.Ms).ToArray();
                passes.Add(new { cache = pass == 0 ? "cold-application-cache" : "warm-disk-cache", firstMs = ordered[0].Ms,
                    eighthMs = ordered[Math.Min(7, ordered.Length - 1)].Ms, allMs = ordered[^1].Ms,
                    images = ordered.Select(r => new { image = r.Index, readyMs = r.Ms, width = r.W, height = r.H }).ToArray() });
                await Task.Delay(1800);
            }
            var idle = Sample();
            File.WriteAllText(Path.Combine(output, "thumbnail-benchmark.json"), JsonSerializer.Serialize(new {
                version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(), allPassed, samples = items.Length, thumbnailEdge = 384,
                method = "同机同组前 16 张，独立空应用缓存，含工作进程启动；首张/第 8 张/全部位图准备完成时间，不含目录扫描、UI 布局和屏幕呈现。OS 文件缓存可能已热。约 20ms 采样本进程及同路径工作进程，无强制 GC/工作集裁剪。原图只读、不随报告分发。",
                passes, peakPrivateBytes = peakPrivate, peakWorkingBytes = peakWorking, peakWorkers, idlePrivateBytes = idle.Private, idleWorkingBytes = idle.Working, idleWorkers = idle.Workers
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { allPassed = false; File.WriteAllText(Path.Combine(output, "thumbnail-benchmark-error.txt"), ex.ToString()); }
        finally { monitorStop.Cancel(); await monitor; }
        return allPassed ? 0 : 1;
    }
}
