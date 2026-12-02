using System.IO;
using System.Text.Json;

namespace Qinglan;

public sealed record ScanResult(List<PhotoItem> Items, int SkippedFolders, int MissingFiles = 0);

public static class LibraryScanner
{
    public static ScanResult Scan(string root, bool recursive, CancellationToken token = default, string? includeFile = null)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("文件夹不存在，或磁盘尚未连接。");
        var pending = new Stack<string>(); pending.Push(root);
        var items = new List<PhotoItem>(); int skipped = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = false, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (string path in Directory.EnumerateFiles(folder, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (!PhotoItem.Extensions.Contains(Path.GetExtension(path)) && !path.Equals(includeFile, StringComparison.OrdinalIgnoreCase)) continue;
                    try { var item = PhotoItem.FromFile(path); item.DisplayPath = Path.GetRelativePath(root, item.Path); items.Add(item); }
                    catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                if (recursive) foreach (string directory in Directory.EnumerateDirectories(folder, "*", options))
                { token.ThrowIfCancellationRequested(); pending.Push(directory); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (folder.Equals(root, StringComparison.OrdinalIgnoreCase)) throw;
                skipped++;
            }
        }
        return new(items, skipped);
    }
    public static ScanResult Favorites(IEnumerable<string> paths, CancellationToken token = default)
    {
        var items = new List<PhotoItem>(); int missing = 0;
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path)) { missing++; continue; }
                var item = PhotoItem.FromFile(path); item.DisplayPath = path; item.IsFavorite = true; items.Add(item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { missing++; }
        }
        return new(items, 0, missing);
    }
}

public sealed class FavoriteStore
{
    private readonly string _path;
    private HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
    public string? LoadWarning { get; }
    public int Count => _paths.Count;
    public FavoriteStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.Root, "favorites.json");
        try
        {
            if (!File.Exists(_path)) return;
            var data = JsonSerializer.Deserialize<FavoriteDocument>(File.ReadAllText(_path)) ?? throw new InvalidDataException();
            if (data.Version != 1 || data.Paths == null) throw new InvalidDataException();
            foreach (string entry in data.Paths)
                if (!string.IsNullOrWhiteSpace(entry) && Path.IsPathFullyQualified(entry)) _paths.Add(Path.GetFullPath(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { LoadWarning = "收藏记录暂时无法读取，原记录已保留。"; }
    }
    public bool Contains(string path) => _paths.Contains(Path.GetFullPath(path));
    public string[] Snapshot() => _paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public bool Toggle(string path)
    {
        path = Path.GetFullPath(path);
        var next = new HashSet<string>(_paths, StringComparer.OrdinalIgnoreCase);
        bool added = next.Add(path); if (!added) next.Remove(path);
        Commit(next); return added;
    }
    public void Relocate(string oldPath, string newPath)
    {
        if (!Contains(oldPath)) return;
        var next = new HashSet<string>(_paths, StringComparer.OrdinalIgnoreCase);
        next.Remove(Path.GetFullPath(oldPath)); next.Add(Path.GetFullPath(newPath)); Commit(next);
    }
    public void Remove(string path)
    {
        if (!Contains(path)) return;
        var next = new HashSet<string>(_paths, StringComparer.OrdinalIgnoreCase); next.Remove(Path.GetFullPath(path)); Commit(next);
    }
    private void Commit(HashSet<string> next)
    {
        if (LoadWarning != null) throw new IOException(LoadWarning + "请先备份并检查 favorites.json。");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new FavoriteDocument { Paths = next.Order(StringComparer.OrdinalIgnoreCase).ToList() }, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _path, true); _paths = next;
        }
        finally { try { File.Delete(temporary); } catch { } }
    }
    public sealed class FavoriteDocument { public int Version { get; set; } = 1; public List<string>? Paths { get; set; } = []; }
}

public static class PhotoFiles
{
    public static string RenameTarget(string source, string stem)
    {
        source = Path.GetFullPath(source);
        if (string.IsNullOrWhiteSpace(stem) || stem != stem.Trim() || stem.EndsWith('.') || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("名称不能为空，不能包含 \\ / : * ? \" < > |，也不能以空格或句点结尾。");
        string reserved = stem.Split('.')[0].ToUpperInvariant();
        if (new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" }.Contains(reserved) ||
            ((reserved.StartsWith("COM") || reserved.StartsWith("LPT")) && reserved.Length == 4 && "0123456789¹²³".Contains(reserved[3])))
            throw new ArgumentException("这个名称是 Windows 保留名称，请换一个。");
        string name = stem + Path.GetExtension(source);
        if (name.Length > 255) throw new ArgumentException("文件名太长，请缩短名称。");
        string parent = Path.GetDirectoryName(source)!;
        string target = Path.GetFullPath(Path.Combine(parent, name));
        if (!string.Equals(Path.GetDirectoryName(target), parent, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("只能修改文件名。");
        return target;
    }
    private static string RequireFile(string path)
    {
        path = Path.GetFullPath(path);
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException("此操作仅支持普通图片文件，不处理文件夹或链接。");
        return path;
    }
    public static string Rename(string source, string stem)
    {
        source = RequireFile(source); string target = RenameTarget(source, stem);
        if (source.Equals(target, StringComparison.Ordinal)) return source;
        if (!source.Equals(target, StringComparison.OrdinalIgnoreCase)) { File.Move(source, target, false); return target; }
        string temporary = Path.Combine(Path.GetDirectoryName(source)!, ".qinglan-rename-" + Guid.NewGuid().ToString("N") + Path.GetExtension(source));
        File.Move(source, temporary, false);
        try { File.Move(temporary, target, false); }
        catch { File.Move(temporary, source, false); throw; }
        return target;
    }
    public static async Task<string> TransferAsync(string source, string destinationFolder, bool move)
    {
        source = RequireFile(source); destinationFolder = Path.GetFullPath(destinationFolder);
        if (!Directory.Exists(destinationFolder)) throw new DirectoryNotFoundException("目标文件夹不存在。");
        string target = Path.Combine(destinationFolder, Path.GetFileName(source));
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase)) throw new IOException("图片已经在这个文件夹中。");
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("目标中已有同名文件，请选择其他文件夹。本次不会覆盖它。");
        if (move) { await Task.Run(() => File.Move(source, target, false)); return target; }
        string temporary = Path.Combine(destinationFolder, ".qinglan-copy-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
                await input.CopyToAsync(output);
            File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(source));
            File.Move(temporary, target, false); return target;
        }
        finally { try { File.Delete(temporary); } catch { } }
    }
    public static string RequireRecyclableFile(string path)
    {
        path = RequireFile(path);
        string root = Path.GetPathRoot(path)!;
        if (path.StartsWith("\\\\") || new DriveInfo(root).DriveType != DriveType.Fixed)
            throw new IOException("此位置不支持本版的回收站操作。可先在资源管理器中查看文件。");
        if (path.Split(Path.DirectorySeparatorChar).Any(segment => segment.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("不处理回收站内部的文件。");
        return path;
    }
    public static string SizeText(long length) => length >= 1024 * 1024 ? $"{length / (1024.0 * 1024):0.##} MB" : length >= 1024 ? $"{length / 1024.0:0.##} KB" : $"{length} 字节";
}
