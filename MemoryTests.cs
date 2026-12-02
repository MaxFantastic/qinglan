using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace Qinglan;

// Measures this process plus its own published-executable workers; no user photos are modified.
public static class MemoryTests
{
    public static int MakeSamples(string folder)
    {
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("MAGICK_MAP_LIMIT", "0");
        ResourceLimits.Memory = 64UL * 1024 * 1024; ResourceLimits.Disk = 2UL * 1024 * 1024 * 1024; ResourceLimits.Thread = 1;
        var samples = new[] { ("01_4800万.jpg", 8000, 6000), ("02_6400万.png", 8000, 8000), ("03_4800万.jpg", 8000, 6000),
            ("04_2400万.webp", 6000, 4000), ("05_4800万.png", 8000, 6000), ("06_4800万.jpg", 6000, 8000) };
        foreach (var (name, width, height) in samples)
        {
            using var image = new MagickImage(new MagickColor((byte)(80 + width % 91), (byte)(120 + height % 73), 180), (uint)width, (uint)height);
            image.Quality = 87; image.Write(Path.Combine(folder, name));
        }
        return 0;
    }
    public static async Task<int> Run(string folder, string output)
    {
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(Path.GetFullPath(output), "cache-" + DateTime.Now.Ticks));
        var items = Directory.EnumerateFiles(folder).Where(p => PhotoItem.Extensions.Contains(Path.GetExtension(p))).OrderBy(p => p).Take(8).Select(PhotoItem.FromFile).ToArray();
        if (items.Length == 0) return 2;
        using var cancel = new CancellationTokenSource(); long peakPrivate = 0, peakWorking = 0; int peakWorkers = 0;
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
        var monitoring = Task.Run(async () => { while (!cancel.IsCancellationRequested) { Sample(); try { await Task.Delay(25, cancel.Token); } catch (OperationCanceledException) { } } });
        var rows = new List<object>(); bool allPassed = true;
        try
        {
            using var previews = new PreviewService(); using var thumbnails = new ThumbnailService(); var gallery = new BitmapLru();
            foreach (var item in items)
            {
                var reply = await thumbnails.LoadAsync(item, 640);
                gallery.Put(item.Path, reply.Bitmap);
            }
            for (int round = 0; round < 2; round++)
            {
                for (int index = 0; index < items.Length; index++)
                {
                    var item = items[index]; var watch = Stopwatch.StartNew();
                    var frame = await previews.LoadAsync(item); var currentMs = watch.Elapsed.TotalMilliseconds;
                    // Match the viewer's static-preview working set, including the next/previous request pattern.
                    foreach (int neighbor in new[] { index + 1, index - 1 })
                        if (neighbor >= 0 && neighbor < items.Length) await previews.LoadAsync(items[neighbor]);
                    var memory = Sample();
                    rows.Add(new { round, file = item.Name, elapsedMs = currentMs, decodedWidth = frame.Bitmap.PixelWidth, decodedHeight = frame.Bitmap.PixelHeight,
                        cacheBytes = previews.CachedBytes, privateBytes = memory.Private, workingBytes = memory.Working, workers = memory.Workers });
                    await Task.Delay(80);
                }
            }
            await Task.Delay(4500); var idle = Sample();
            File.WriteAllText(Path.Combine(output, "memory-report.json"), JsonSerializer.Serialize(new {
                version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(), allPassed,
                method = "同组生成的大图，独立冷应用缓存；顺序生成缩略图，两轮切图及前后项请求，25ms 采样本进程与同路径解码子进程。包含空闲 4.5 秒；不强制 GC、不裁剪工作集。无桌面渲染，数值不能代表所有电脑或图库。",
                peakPrivateBytes = peakPrivate, peakWorkingBytes = peakWorking, peakWorkers, idlePrivateBytes = idle.Private, idleWorkingBytes = idle.Working, idleWorkers = idle.Workers, images = rows
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            allPassed = false;
            File.WriteAllText(Path.Combine(output, "memory-error.txt"), ex.ToString());
        }
        finally { cancel.Cancel(); await monitoring; }
        return allPassed ? 0 : 1;
    }
}
