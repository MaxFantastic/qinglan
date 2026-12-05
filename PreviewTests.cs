using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using ImageMagick.Drawing;

namespace Qinglan;

public static class PreviewTests
{
    public static async Task<int> Benchmark(string folder, string output)
    {
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(output, "cache-" + DateTime.Now.Ticks));
        var items = Directory.EnumerateFiles(folder).Where(p => new[] { ".jpg", ".jpeg", ".png" }.Contains(Path.GetExtension(p).ToLowerInvariant()))
            .OrderBy(p => Path.GetFileName(p), NaturalSort.Instance).Take(7).Select(PhotoItem.FromFile).ToArray();
        if (items.Length == 0) throw new IOException("没有可测试的图片");
        using var old = new ImageService(); using var current = new PreviewService();
        var rows = new List<object>(); var oldTimes = new List<double>(); var newTimes = new List<double>(); var hitTimes = new List<double>();
        foreach (var item in items)
        {
            var watch = Stopwatch.StartNew();
            var decoded = await old.DecodeAsync(item, 4096);
            double decodeMs = watch.Elapsed.TotalMilliseconds;
            if (!decoded.Ok) throw new IOException(decoded.Error);
            _ = await Task.Run(() => ImageService.LoadBitmap(decoded.Output!));
            double beforeMs = watch.Elapsed.TotalMilliseconds;
            watch.Restart(); var frame = await current.LoadAsync(item); double afterMs = watch.Elapsed.TotalMilliseconds;
            watch.Restart(); var again = current.TryGet(item); double cachedMs = watch.Elapsed.TotalMilliseconds;
            if (!ReferenceEquals(frame, again)) throw new Exception("缓存未命中");
            oldTimes.Add(beforeMs); newTimes.Add(afterMs); hitTimes.Add(cachedMs);
            rows.Add(new { image = rows.Count + 1, item.Length, frame.Width, frame.Height, oldDecodeAndPngWriteMs = decodeMs,
                oldTotalMs = beforeMs, newTotalMs = afterMs, residentLookupMs = cachedMs, frame.Decoder });
        }
        static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
        var report = new { version = "0.7.0", samples = items.Length,
            method = "同机顺序测试；旧版链路使用空应用磁盘缓存，新版使用空大图内存缓存。包含解码完成与像素准备，不包含屏幕呈现；操作系统文件缓存可能已热。首个样本包含各自管线初始化。",
            oldMedianMs = Median(oldTimes), newMedianMs = Median(newTimes), residentMedianMs = Median(hitTimes), images = rows };
        File.WriteAllText(Path.Combine(output, "preview-benchmark.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    public static async Task<int> Run(string folder)
    {
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(folder, "cache-data"));
        var results = new List<object>(); bool allPassed = true;
        void Check(string name, bool passed) { results.Add(new { test = name, passed }); allPassed &= passed; }
        using var previews = new PreviewService(); using var reference = new ImageService();
        for (int orientation = 1; orientation <= 8; orientation++)
        {
            string path = Path.Combine(folder, $"方向 {orientation}.jpg");
            using (var image = new MagickImage(MagickColors.Black, 128, 96))
            {
                new Drawables().FillColor(MagickColors.Red).Rectangle(0, 0, 63, 47)
                    .FillColor(MagickColors.Lime).Rectangle(64, 0, 127, 47)
                    .FillColor(MagickColors.Blue).Rectangle(0, 48, 63, 95)
                    .FillColor(MagickColors.Yellow).Rectangle(64, 48, 127, 95).Draw(image);
                var exif = new ExifProfile(); exif.SetValue(ExifTag.Orientation, (ushort)orientation); image.SetProfile(exif);
                image.Orientation = (OrientationType)orientation; image.Quality = 100; image.Write(path);
            }
            var item = PhotoItem.FromFile(path); var fast = await previews.LoadAsync(item);
            var baseline = await reference.DecodeAsync(item, 4096); var expected = ImageService.LoadBitmap(baseline.Output!);
            bool matches = fast.Width == baseline.Width && fast.Height == baseline.Height && fast.Decoder == "Windows WIC";
            matches &= fast.Bitmap.PixelWidth == expected.PixelWidth && fast.Bitmap.PixelHeight == expected.PixelHeight;
            foreach (double y in new[] { .25, .75 }) foreach (double x in new[] { .25, .75 })
            {
                byte[] a = Pixel(fast.Bitmap, x, y), b = Pixel(expected, x, y);
                matches &= a.Zip(b).All(pair => Math.Abs(pair.First - pair.Second) <= 8);
            }
            Check($"native-exif-orientation-{orientation}", matches);
        }
        string transparent = Path.Combine(folder, "透明.png");
        using (var image = new MagickImage(new MagickColor(240, 20, 50, 128), 120, 80)) image.Write(transparent);
        var pngItem = PhotoItem.FromFile(transparent);
        var tasks = Enumerable.Range(0, 8).Select(_ => previews.LoadAsync(pngItem)).ToArray(); var frames = await Task.WhenAll(tasks);
        Check("deduplicate-concurrent-requests", frames.All(f => ReferenceEquals(f, frames[0])));
        byte[] alpha = Pixel(frames[0].Bitmap, .5, .5);
        Check("transparent-png-premultiplied", alpha[3] is >= 126 and <= 130 && alpha[2] is >= 118 and <= 122);
        Check("transparent-png-detects-alpha", frames[0].HasAlpha);
        var opaqueFrame = await previews.LoadAsync(PhotoItem.FromFile(Path.Combine(folder, "方向 1.jpg")));
        Check("opaque-jpg-reports-no-alpha", !opaqueFrame.HasAlpha);
        Check("resident-cache-hit", ReferenceEquals(frames[0], previews.TryGet(pngItem)));
        using (var unlocked = new FileStream(transparent, FileMode.Open, FileAccess.Read, FileShare.None)) Check("native-source-file-unlocked", unlocked.Length > 0);
        using (var smallCache = new PreviewService(70_000))
        {
            var a = PhotoItem.FromFile(Path.Combine(folder, "方向 1.jpg")); var b = PhotoItem.FromFile(Path.Combine(folder, "方向 2.jpg"));
            await smallCache.LoadAsync(a); await smallCache.LoadAsync(b);
            Check("preview-lru-budget-and-eviction", smallCache.CachedBytes <= 70_000 && smallCache.TryGet(a) == null && smallCache.TryGet(b) != null);
        }
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel(); bool rejected = false;
            try { await previews.LoadAsync(pngItem, canceled.Token); } catch (OperationCanceledException) { rejected = true; }
            Check("canceled-navigation-no-result", rejected);
        }
        string broken = Path.Combine(folder, "损坏.jpg"); File.WriteAllText(broken, "broken image");
        bool failed = false; try { await previews.LoadAsync(PhotoItem.FromFile(broken)); } catch (IOException) { failed = true; }
        Check("preview-bad-file-recovery", failed && (await previews.LoadAsync(pngItem)).Width == 120);
        string webp = Path.Combine(folder, "备用.webp");
        using (var image = new MagickImage(MagickColors.Coral, 240, 160)) image.Write(webp);
        var fallback = await previews.LoadAsync(PhotoItem.FromFile(webp));
        Check("preview-magick-fallback", fallback.Decoder == "Magick" && fallback.Width == 240 && fallback.Bitmap.IsFrozen);
        string big = Path.Combine(folder, "large.jpg");
        using (var image = new MagickImage(MagickColors.LightSkyBlue, 6000, 4000)) image.Write(big);
        var large = await previews.LoadAsync(PhotoItem.FromFile(big));
        Check("native-preview-fits-memory-saving-resolution", large.Width == 6000 && large.Height == 4000 && large.Bitmap.PixelWidth == 1600 && large.Bitmap.PixelHeight <= 1600);
        var bigItem = PhotoItem.FromFile(big);
        Check("fit-preview-does-not-satisfy-a-sharper-request", previews.TryGet(bigItem, 4096) == null);
        long beforeSharpening = previews.CachedBytes, oldBytes = (long)large.Bitmap.PixelWidth * large.Bitmap.PixelHeight * 4;
        var sharp = await previews.LoadAsync(bigItem, size: 3200);
        long sharpBytes = (long)sharp.Bitmap.PixelWidth * sharp.Bitmap.PixelHeight * 4;
        Check("zoom-loads-more-detail-without-retaining-duplicate-resolution", sharp.Bitmap.PixelWidth == 3200 && previews.CachedBytes == beforeSharpening - oldBytes + sharpBytes);
        Check("lower-resolution-request-reuses-the-sharper-frame", ReferenceEquals(sharp, await previews.LoadAsync(bigItem, size: 960)));
        previews.Remove(bigItem); Check("single-item-remove-evicts-target-only", previews.TryGet(bigItem, 0) == null && previews.TryGet(pngItem, 0) != null);
        previews.Clear(); Check("return-to-gallery-can-release-preview-cache", previews.CachedBytes == 0 && previews.TryGet(bigItem, 0) == null);
        using (var work = new PreviewService())
        using (var cancelDecode = new CancellationTokenSource(1))
        {
            bool stopped = false; try { await work.LoadAsync(bigItem, cancelDecode.Token, 4096); } catch (OperationCanceledException) { stopped = true; }
            await Task.Delay(350);
            Check("canceled-native-decode-does-not-enter-cache", stopped && work.CachedBytes == 0);
        }
        using (var recycling = new ImageService())
        {
            var reply = await recycling.DecodeAsync(PhotoItem.FromFile(webp), 384);
            await Task.Delay(1700);
            Check("idle-native-decoder-exits-and-can-restart", reply.Ok && recycling.ActiveWorkerCount == 0 && (await recycling.DecodeAsync(PhotoItem.FromFile(webp), 640)).Ok);
        }
        using (var cancelWorker = new CancellationTokenSource(1))
        using (var disposable = new ImageService())
        {
            bool stopped = false; try { await disposable.DecodeAsync(bigItem, 960, cancelWorker.Token); } catch (OperationCanceledException) { stopped = true; }
            await Task.Delay(200);
            Check("thumbnail-worker-cancel-stops-without-caching-a-result", stopped && disposable.ActiveWorkerCount == 0);
        }
        bool stableZoom = false, squareFits = false, noNavigationPop = false, upgradeDoesNotOpen = false; Exception? uiError = null;
        var sta = new Thread(() =>
        {
            try
            {
                var view = new ZoomImageView(); view.Measure(new Size(1200, 800)); view.Arrange(new Rect(0, 0, 1200, 800));
                view.SetImage(frames[0].Bitmap, 1200, 800); view.Rotate(); view.Zoom(1.25);
                double before = view.ZoomPercent; int turn = view.Rotation;
                view.UpgradeImage(frames[0].Bitmap, 1200, 800);
                stableZoom = Math.Abs(before - view.ZoomPercent) < .001 && turn == view.Rotation;
                view.SetImage(null); view.UpgradeImage(frames[0].Bitmap, 1000, 1000);
                squareFits = view.ZoomPercent > 1 && view.ZoomPercent < 100;
                view.BeginOpen(null); noNavigationPop = !view.IsOpening;
                view.UpgradeImage(frames[0].Bitmap, 1000, 1000); upgradeDoesNotOpen = !view.IsOpening;
            }
            catch (Exception ex) { uiError = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA); sta.Start(); sta.Join();
        Check("progressive-upgrade-keeps-zoom-and-rotation", stableZoom && uiError == null);
        Check("uncached-square-preview-fits", squareFits && uiError == null);
        Check("direct-open-without-a-gallery-origin-has-no-pop-animation", noNavigationPop && uiError == null);
        Check("detail-upgrade-does-not-start-an-open-animation", upgradeDoesNotOpen && uiError == null);

        // Long-image pixel budget & decode test, ICC transform, and ImageExporter test
        int normalMax = PreviewService.MaxEdgeForDimensions(6000, 4000);
        int tallMax = PreviewService.MaxEdgeForDimensions(1080, 18000);
        Check("long-image-edge-budget-expands-for-tall-screenshots", normalMax == 4096 && tallMax > 4096 && tallMax <= 16384 && (long)tallMax * (1080L * tallMax / 18000) <= PreviewService.MaxPreviewPixels + 20000);

        string tallPath = Path.Combine(folder, "tall-strip.jpg");
        using (var tallImg = new MagickImage(MagickColors.Teal, 600, 6000)) { tallImg.Quality = 85; tallImg.Write(tallPath); }
        var tallFrame = await previews.LoadAsync(PhotoItem.FromFile(tallPath), size: 6144);
        Check("tall-image-decodes-beyond-4096-limit", tallFrame.Bitmap.PixelHeight == 6000 && tallFrame.Bitmap.PixelWidth == 600);

        string iccPath = Path.Combine(folder, "adobe-icc.jpg");
        using (var iccImg = new MagickImage(MagickColors.OrangeRed, 160, 120))
        {
            iccImg.SetProfile(ColorProfiles.AdobeRGB1998);
            iccImg.Write(iccPath);
        }
        var iccReply = await reference.DecodeAsync(PhotoItem.FromFile(iccPath), 160);
        Check("magick-icc-transform-succeeds", iccReply.Ok && iccReply.Width == 160 && iccReply.Height == 120);

        string exportedJpg = Path.Combine(folder, "exported-rotated.jpg");
        await ImageExporter.ExportAsync(transparent, exportedJpg, rotationDegrees: 90, quality: 92);
        using (var expInfo = new MagickImage(exportedJpg))
            Check("image-exporter-converts-and-rotates", expInfo.Format == MagickFormat.Jpeg && expInfo.Width == 80 && expInfo.Height == 120);

        File.WriteAllText(Path.Combine(folder, "preview-test-report.json"), JsonSerializer.Serialize(new { version = "0.7.0", allPassed, tests = results, uiError = uiError?.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
    private static byte[] Pixel(BitmapSource source, double x, double y)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var bytes = new byte[4]; converted.CopyPixels(new Int32Rect((int)(source.PixelWidth * x), (int)(source.PixelHeight * y), 1, 1), bytes, 4, 0); return bytes;
    }
}


