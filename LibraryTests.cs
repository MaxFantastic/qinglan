using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ImageMagick;

namespace Qinglan;

public static class LibraryTests
{
    public static async Task<int> Run(string output)
    {
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        string root = Path.Combine(output, "fixtures-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var results = new List<object>(); bool allPassed = true;
        void Check(string name, bool passed) { results.Add(new { test = name, passed }); allPassed &= passed; }
        static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
        async Task Case(string name, Func<Task> body)
        {
            try { await body(); } catch (Exception ex) { results.Add(new { test = name, passed = false, error = ex.ToString(), transferFlags = ex.Data["TransferFlags"] }); allPassed = false; }
        }
        string gallery = Path.Combine(root, "图库"); Directory.CreateDirectory(gallery);
        void Image(string path) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var image = new MagickImage(MagickColors.Coral, 48, 32); image.Write(path); }
        string first = Path.Combine(gallery, "1.png"); Image(first);
        Image(Path.Combine(gallery, "旅行", "海边", "2.png")); Image(Path.Combine(gallery, "旅行", "室内", "2.png"));
        string hidden = Path.Combine(gallery, "隐藏.png"); Image(hidden); File.SetAttributes(hidden, FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(gallery, "说明.txt"), "not an image");
        await Case("scanning", () =>
        {
            var shallow = LibraryScanner.Scan(gallery, false); var recursive = LibraryScanner.Scan(gallery, true);
            Check("scan-current-directory-only", shallow.Items.Count == 1 && shallow.Items[0].Name == "1.png");
            Check("scan-subdirectories-duplicate-names-distinct", recursive.Items.Count == 3 && recursive.Items.Select(p => p.Path).Distinct().Count() == 3 && recursive.Items.Count(p => p.DisplayPath!.Contains("旅行")) == 2);
            using var canceled = new CancellationTokenSource(); canceled.Cancel(); bool stopped = false;
            try { LibraryScanner.Scan(gallery, true, canceled.Token); } catch (OperationCanceledException) { stopped = true; }
            Check("recursive-scan-cancellation", stopped);
            return Task.CompletedTask;
        });
        await Case("directory-link", () =>
        {
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(gallery, "循环链接"), gallery);
                Check("recursive-scan-skips-directory-link", LibraryScanner.Scan(gallery, true).Items.Count == 3);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            { results.Add(new { test = "recursive-scan-skips-directory-link", skipped = true, reason = "当前测试身份没有创建符号链接的权限；扫描器明确排除 ReparsePoint。" }); }
            return Task.CompletedTask;
        });
        string storePath = Path.Combine(root, "data", "favorites.json"); var favorites = new FavoriteStore(storePath);
        await Case("favorites", () =>
        {
            favorites.Toggle(first); var loaded = new FavoriteStore(storePath);
            Check("favorite-persisted-across-reload", loaded.Count == 1 && loaded.Contains(first));
            loaded.Toggle(first.ToUpperInvariant());
            Check("favorite-path-case-insensitive", new FavoriteStore(storePath).Count == 0);
            loaded.Toggle(first); string offline = Path.Combine(root, "离线磁盘", "a.jpg"); loaded.Toggle(offline);
            var available = LibraryScanner.Favorites(loaded.Snapshot());
            Check("offline-favorite-kept-without-copying-original", available.Items.Count == 1 && available.MissingFiles == 1 && new FavoriteStore(storePath).Count == 2);
            string brokenPath = Path.Combine(root, "broken-favorites.json"); File.WriteAllText(brokenPath, "broken json");
            var broken = new FavoriteStore(brokenPath); bool rejected = false;
            try { broken.Toggle(first); } catch (IOException) { rejected = true; }
            Check("corrupt-favorites-not-overwritten", rejected && File.ReadAllText(brokenPath) == "broken json");
            return Task.CompletedTask;
        });
        await Case("rename", () =>
        {
            string source = Path.Combine(root, "文 件.png"); Image(source); string hash = Hash(source);
            string renamed = PhotoFiles.Rename(source, "新名称");
            Check("rename-preserves-extension-and-bytes", Path.GetFileName(renamed) == "新名称.png" && !File.Exists(source) && Hash(renamed) == hash);
            string conflict = Path.Combine(root, "冲突.png"); File.WriteAllText(conflict, "keep target"); bool blocked = false;
            try { PhotoFiles.Rename(renamed, "冲突"); } catch (IOException) { blocked = true; }
            Check("rename-collision-no-overwrite", blocked && Hash(renamed) == hash && File.ReadAllText(conflict) == "keep target");
            bool allInvalid = true;
            foreach (string invalid in new[] { "", "CON", "LPT1", "COM¹", "../escape", "bad.", "bad ", "..", "a/b", "a:b" })
            { try { PhotoFiles.RenameTarget(renamed, invalid); allInvalid = false; } catch (ArgumentException) { } }
            Check("rename-rejects-invalid-and-traversal-names", allInvalid);
            string mixed = PhotoFiles.Rename(renamed, "CaseName"); string upper = PhotoFiles.Rename(mixed, "CASENAME");
            Check("rename-case-only", Directory.EnumerateFiles(root).Any(p => Path.GetFileName(p) == "CASENAME.png") && Hash(upper) == hash);
            var local = new FavoriteStore(Path.Combine(root, "rename-favorites.json")); local.Toggle(upper);
            string final = PhotoFiles.Rename(upper, "最后名称"); local.Relocate(upper, final);
            Check("rename-updates-favorite-path", new FavoriteStore(Path.Combine(root, "rename-favorites.json")).Contains(final) && !local.Contains(upper));
            return Task.CompletedTask;
        });
        await Case("copy-and-move", async () =>
        {
            string copies = Path.Combine(root, "副本"); string moves = Path.Combine(root, "移动目标"); Directory.CreateDirectory(copies); Directory.CreateDirectory(moves);
            string hash = Hash(first); var copied = await PhotoFiles.TransferAsync(first, copies, false);
            Check("copy-keeps-original-and-bytes", File.Exists(first) && Hash(copied) == hash);
            bool rejected = false; try { await PhotoFiles.TransferAsync(first, copies, false); } catch (IOException) { rejected = true; }
            Check("copy-collision-no-overwrite", rejected && Hash(copied) == hash);
            var local = new FavoriteStore(Path.Combine(root, "move-favorites.json")); local.Toggle(copied);
            string moved = await PhotoFiles.TransferAsync(copied, moves, true); local.Relocate(copied, moved);
            Check("move-keeps-bytes-updates-favorite", !File.Exists(copied) && Hash(moved) == hash && local.Contains(moved) && !local.Contains(copied));
            Check("copy-no-incomplete-temporary-file", !Directory.EnumerateFiles(copies, ".qinglan-copy-*").Any());
        });
        await Case("recycle-guard", () =>
        {
            var sink = new ShellFiles.RecycleSink();
            Check("recycle-rejects-non-recycle-delete", sink.PreDeleteItem(0, null!) < 0 && sink.Rejected);
            Check("recycle-allows-recycle-delete", sink.PreDeleteItem(0x80, null!) == 0 && !sink.Rejected);
            return Task.CompletedTask;
        });
        await Case("native-recycle-and-restore-own-fixture", async () =>
        {
            string source = Path.Combine(root, "回收验证-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(source, "Qinglan disposable recycle test fixture"); string hash = Hash(source);
            var recycled = await ShellFiles.RecycleAsync(source);
            Check("native-recycle-own-fixture", !File.Exists(source) && File.Exists(recycled) && recycled.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase));
            await ShellFiles.RestoreFixtureAsync(recycled, source);
            Check("native-recycle-fixture-restored", File.Exists(source) && Hash(source) == hash);
        });
        await Case("archive-zip-viewing", () =>
        {
            string zipPath = Path.Combine(root, "comic.cbz");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                string tmpImg1 = Path.Combine(root, "z10.png"); Image(tmpImg1);
                string tmpImg2 = Path.Combine(root, "z2.png"); Image(tmpImg2);
                zip.CreateEntryFromFile(tmpImg1, "Ch1/10.png");
                zip.CreateEntryFromFile(tmpImg2, "Ch1/2.png");
                zip.CreateEntryFromFile(tmpImg2, "__MACOSX/._2.png");
                var txt = zip.CreateEntry("readme.txt");
                using var w = new StreamWriter(txt.Open()); w.Write("ignored");
            }
            string extractDir;
            using (var session = ArchiveLibrary.Open(zipPath))
            {
                extractDir = session.ExtractRoot;
                Check("archive-extracts-sorted-images-only", session.Items.Count == 2 && session.Items[0].Name == "2.png" && session.Items[1].Name == "10.png" && Directory.Exists(extractDir));
            }
            Check("archive-dispose-cleans-temp-dir", !Directory.Exists(extractDir));
            return Task.CompletedTask;
        });
        File.WriteAllText(Path.Combine(output, "library-test-report.json"), JsonSerializer.Serialize(new { version = "0.7.0", allPassed, tests = results }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
}

