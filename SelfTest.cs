using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using ImageMagick;

namespace Qinglan;

public static class SelfTest
{
    public static int MakeSamples(string folder)
    {
        Directory.CreateDirectory(folder);
        string[][] colors = [ ["#9BDAD4", "#3C929A", "#21676E", "#FFE8BC"], ["#F1C9AC", "#CE827D", "#834F68", "#FFF4D7"], ["#BCCCF1", "#6D82BB", "#424D82", "#F6DEC3"], ["#C4DDBB", "#7AAB92", "#386A66", "#F8ECD2"], ["#E9D8CC", "#AD9B98", "#766D81", "#EFD8B0"], ["#ABD2E8", "#538BA7", "#2B617C", "#FFF1C7"] ];
        (int W, int H)[] sizes = [(1200, 850), (850, 1200), (1100, 800), (1300, 750), (900, 1250), (1000, 1000)];
        string[] names = ["山野", "海风", "日落", "林间", "远山", "晴空"];
        for (int i = 0; i < 18; i++)
        {
            var c = colors[i % colors.Length]; var s = sizes[(i + i / 6) % sizes.Length];
            int h = (int)(1000.0 * s.H / s.W);
            string shapes = (i % 3) switch
            {
                0 => $"<path d='M-50 {h*.87:0} L300 {h*.44:0} L650 {h*.88:0} L1050 {h*.48:0} V{h+40} H-50Z' fill='{c[1]}'/><path d='M-50 {h*.98:0} L530 {h*.62:0} L1050 {h*.94:0} V{h+40} H-50Z' fill='{c[2]}'/>",
                1 => $"<path d='M0 {h*.64:0} Q300 {h*.52:0} 650 {h*.66:0} T1100 {h*.62:0} V{h} H0Z' fill='{c[1]}'/><path d='M0 {h*.85:0} Q450 {h*.65:0} 1000 {h*.82:0} V{h} H0Z' fill='{c[2]}'/>",
                _ => $"<rect x='170' y='{h*.4:0}' width='230' height='{h*.5:0}' rx='110' fill='{c[1]}'/><rect x='430' y='{h*.56:0}' width='400' height='{h*.5:0}' rx='190' fill='{c[2]}'/>",
            };
            string svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='{s.W}' height='{s.H}' viewBox='0 0 1000 {h}'><defs><linearGradient id='g' x2='0' y2='1'><stop stop-color='{c[0]}'/><stop offset='1' stop-color='{c[3]}'/></linearGradient></defs><rect width='1000' height='{h}' fill='url(#g)'/><circle cx='{680-i%4*60}' cy='{h*.26:0}' r='92' fill='{c[3]}'/>{shapes}</svg>";
            using var image = new MagickImage(Encoding.UTF8.GetBytes(svg), new MagickReadSettings { Format = MagickFormat.Svg });
            image.Quality = 87;
            string extension = (i % 3) switch { 0 => ".jpg", 1 => ".png", _ => ".webp" };
            image.Write(Path.Combine(folder, $"{i+1:00}_{names[i % names.Length]}{extension}"));
        }
        return 0;
    }

    public static async Task<int> Run(string folder)
    {
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(folder, "cache-data"));
        var results = new List<object>();
        using var service = new ImageService();
        bool allPassed = true;
        var formats = new (string Extension, MagickFormat Format)[]
        { ("jpg", MagickFormat.Jpeg), ("png", MagickFormat.Png), ("webp", MagickFormat.WebP), ("gif", MagickFormat.Gif), ("tiff", MagickFormat.Tiff), ("bmp", MagickFormat.Bmp), ("ico", MagickFormat.Ico), ("avif", MagickFormat.Avif), ("heic", MagickFormat.Heic), ("jxl", MagickFormat.Jxl), ("psd", MagickFormat.Psd) };
        foreach (var format in formats)
        {
            try
            {
                string path = Path.Combine(folder, "中文 样本." + format.Extension);
                if (format.Extension == "heic" && File.Exists(Path.Combine(folder, "sample.heic")))
                {
                    path = Path.Combine(folder, "sample.heic");
                    using var info = new MagickImage(path);
                    var heicResult = await service.DecodeAsync(PhotoItem.FromFile(path), 128);
                    bool heicPassed = heicResult.Ok && heicResult.Width > 0 && heicResult.Height > 0;
                    results.Add(new { test="decode-real-heic", passed=heicPassed, heicResult.Width, heicResult.Height, heicResult.Error }); allPassed &= heicPassed; continue;
                }
                using (var image = new MagickImage(MagickColors.Coral, 160, 96)) { image.Format = format.Format; image.Quality = 70; image.Write(path); }
                var watch = Stopwatch.StartNew();
                var result = await service.DecodeAsync(PhotoItem.FromFile(path), 128);
                bool passed = result.Ok && result.Width == 160 && result.Height == 96 && File.Exists(result.Output);
                allPassed &= passed;
                results.Add(new { test = "decode", format.Extension, passed, elapsedMs = watch.ElapsedMilliseconds, result.Error });
            }
            catch (Exception ex) { results.Add(new { test = "decode", format.Extension, passed = false, error = ex.Message }); allPassed = false; }
        }
        try
        {
            var jpeg = await service.DecodeAsync(PhotoItem.FromFile(Path.Combine(folder, "中文 样本.jpg")), 4096);
            var jpegPreview = ImageService.LoadBitmap(jpeg.Output!);
            bool jpegPassed = jpeg.Ok && jpegPreview.PixelWidth == 160 && jpegPreview.PixelHeight == 96;
            results.Add(new { test = "jpeg-preview-no-upscale", passed = jpegPassed, jpegPreview.PixelWidth, jpegPreview.PixelHeight }); allPassed &= jpegPassed;
            string path = Path.Combine(folder, "矢量.svg");
            File.WriteAllText(path, "<svg xmlns='http://www.w3.org/2000/svg' width='200' height='100'><rect width='200' height='100' fill='#319EB2'/></svg>");
            var result = await service.DecodeAsync(PhotoItem.FromFile(path), 128);
            bool passed = result.Ok && result.Width == 200 && result.Height == 100;
            results.Add(new { test = "svg", passed, result.Error }); allPassed &= passed;
            string broken = Path.Combine(folder, "损坏.jpg"); File.WriteAllText(broken, "This is not a JPEG file");
            var bad = await service.DecodeAsync(PhotoItem.FromFile(broken), 128);
            var good = await service.DecodeAsync(PhotoItem.FromFile(path), 160);
            passed = !bad.Ok && good.Ok;
            results.Add(new { test = "bad-file-then-recovery", passed }); allPassed &= passed;
            string big = Path.Combine(folder, "large.png");
            using (var image = new MagickImage(MagickColors.LightSkyBlue, 5000, 3000)) image.Write(big);
            var watch = Stopwatch.StartNew(); var large = await service.DecodeAsync(PhotoItem.FromFile(big), 640);
            var preview = ImageService.LoadBitmap(large.Output!);
            passed = large.Ok && large.Width == 5000 && Math.Max(preview.PixelWidth, preview.PixelHeight) <= 640;
            results.Add(new { test = "large-downsample", passed, elapsedMs = watch.ElapsedMilliseconds, preview.PixelWidth, preview.PixelHeight }); allPassed &= passed;
        }
        catch (Exception ex) { results.Add(new { test = "other-images", passed = false, error = ex.ToString() }); allPassed = false; }
        var items = Enumerable.Range(0, 10000).Select(i => new PhotoItem { Path = "test" + i, Width = 600 + i % 17 * 71, Height = 500 + i % 13 * 87 }).ToList();
        var layout = new WallLayout(); var timer = Stopwatch.StartNew(); layout.Build(items, 1024, 200, false); timer.Stop();
        bool layoutPassed = layout.Entries.Count == items.Count && layout.Query(3000, 3700).Count() < 100;
        foreach (var column in layout.Columns)
            for (int i = 1; i < column.Count; i++) layoutPassed &= column[i].Bounds.Top >= column[i-1].Bounds.Bottom;
        results.Add(new { test = "masonry-10000-no-overlap", passed = layoutPassed, elapsedMs = timer.Elapsed.TotalMilliseconds, visibleItems = layout.Query(3000, 3700).Count() }); allPassed &= layoutPassed;
        var names = new[] { "10.jpg", "2.jpg", "1.jpg" }.OrderBy(n => n, NaturalSort.Instance).ToArray();
        bool sortPassed = names.SequenceEqual(new[] { "1.jpg", "2.jpg", "10.jpg" });
        results.Add(new { test = "natural-sort", passed = sortPassed }); allPassed &= sortPassed;
        File.WriteAllText(Path.Combine(folder, "test-report.json"), JsonSerializer.Serialize(new { allPassed, version = "0.7.0", tests = results }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
}



