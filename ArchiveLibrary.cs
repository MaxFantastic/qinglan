using System.IO;
using System.IO.Compression;

namespace Qinglan;

public sealed class ArchiveSession : IDisposable
{
    public string ArchivePath { get; }
    public string ExtractRoot { get; }
    public List<PhotoItem> Items { get; }
    public int SkippedCount { get; }
    public bool TruncatedByBudget { get; }

    public ArchiveSession(string archivePath, string extractRoot, List<PhotoItem> items, int skippedCount, bool truncatedByBudget)
    {
        ArchivePath = archivePath;
        ExtractRoot = extractRoot;
        Items = items;
        SkippedCount = skippedCount;
        TruncatedByBudget = truncatedByBudget;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(ExtractRoot))
                Directory.Delete(ExtractRoot, true);
        }
        catch { }
    }
}

public static class ArchiveLibrary
{
    private const long MaxEntryBytes = 128L * 1024 * 1024;
    private const long MaxSessionBytes = 512L * 1024 * 1024;

    public static bool IsArchive(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".cbz";

    public static void CleanupStaleSessions()
    {
        try
        {
            string cacheRoot = Path.Combine(AppPaths.Root, "ArchiveCache");
            if (!Directory.Exists(cacheRoot)) return;
            var cutoff = DateTime.UtcNow.AddHours(-6);
            foreach (string dir in Directory.EnumerateDirectories(cacheRoot))
            {
                try
                {
                    if (Directory.GetCreationTimeUtc(dir) < cutoff)
                        Directory.Delete(dir, true);
                }
                catch { }
            }
        }
        catch { }
    }

    public static ArchiveSession Open(string archivePath, CancellationToken token = default)
    {
        archivePath = Path.GetFullPath(archivePath);
        if (!File.Exists(archivePath)) throw new FileNotFoundException("找不到这个压缩包文件。", archivePath);

        string extractRoot = Path.GetFullPath(Path.Combine(AppPaths.Root, "ArchiveCache", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(extractRoot);
        string extractPrefix = extractRoot.EndsWith(Path.DirectorySeparatorChar) ? extractRoot : extractRoot + Path.DirectorySeparatorChar;

        var items = new List<PhotoItem>();
        int skipped = 0;
        bool truncated = false;
        long totalBytes = 0;

        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var entries = zip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name) &&
                            !e.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) &&
                            PhotoItem.Extensions.Contains(Path.GetExtension(e.Name)))
                .OrderBy(e => e.FullName, NaturalSort.Instance)
                .ToArray();

            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Length <= 0 || entry.Length > MaxEntryBytes) { skipped++; continue; }
                if (totalBytes + entry.Length > MaxSessionBytes) { truncated = true; break; }

                string sanitized = SanitizeRelativePath(entry.FullName);
                if (string.IsNullOrEmpty(sanitized)) { skipped++; continue; }

                string target = Path.GetFullPath(Path.Combine(extractRoot, sanitized));
                if (!target.StartsWith(extractPrefix, StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var src = entry.Open())
                using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
                {
                    long written = CopyLimited(src, dst, MaxEntryBytes, token);
                    totalBytes += written;
                }

                var item = PhotoItem.FromFile(target);
                item.DisplayPath = entry.FullName.Replace('/', '\\');
                items.Add(item);
            }
            return new ArchiveSession(archivePath, extractRoot, items, skipped, truncated);
        }
        catch
        {
            try { if (Directory.Exists(extractRoot)) Directory.Delete(extractRoot, true); } catch { }
            throw;
        }
    }

    private static string SanitizeRelativePath(string entryName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var segments = entryName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var clean = new List<string>(segments.Length);
        foreach (string seg in segments)
        {
            if (seg == "." || seg == "..") return "";
            var chars = seg.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
            string s = new string(chars).Trim();
            if (s.Length == 0) return "";
            clean.Add(s);
        }
        return clean.Count == 0 ? "" : Path.Combine(clean.ToArray());
    }

    private static long CopyLimited(Stream src, Stream dst, long maxBytes, CancellationToken token)
    {
        byte[] buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            total += read;
            if (total > maxBytes) throw new InvalidDataException("压缩包条目超出单文件限制");
            dst.Write(buffer, 0, read);
        }
        return total;
    }
}
