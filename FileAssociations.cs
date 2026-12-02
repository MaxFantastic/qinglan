using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Qinglan;

public sealed record AssociationFormat(string Extension, string Description, string Group, bool Common = false);
public sealed record DefaultHandler(string? ProgId, string? Name);

public static class FileAssociations
{
    public const string RegisteredName = "Qinglan";
    public const string ProgId = "Qinglan.Image.1";
    public const string CapabilitiesPath = @"Software\QinglanPrototype\Capabilities";
    public const string IntegrationPath = @"Software\QinglanPrototype\Integration";
    public const string ClassesPath = @"Software\Classes";
    public const string ApplicationsPath = @"Software\Classes\Applications\Qinglan.exe";
    public static string SettingsUri => "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(RegisteredName);
    public static readonly IReadOnlyList<AssociationFormat> Formats = new AssociationFormat[] {
        new(".jpg", "JPEG 图片", "常见图片", true), new(".jpeg", "JPEG 图片", "常见图片", true), new(".jfif", "JPEG 图片", "常见图片", true),
        new(".png", "PNG 图片", "常见图片", true), new(".gif", "GIF 图片 / 动图", "常见图片", true), new(".webp", "WebP 图片 / 动图", "常见图片", true),
        new(".bmp", "位图", "常见图片", true), new(".tif", "TIFF · 第一页", "常见图片", true), new(".tiff", "TIFF · 第一页", "常见图片", true), new(".ico", "图标 · 首帧", "常见图片", true),
        new(".heic", "HEIC 图片", "更多图片格式"), new(".heif", "HEIF 图片", "更多图片格式"), new(".avif", "AVIF 图片", "更多图片格式"), new(".jxl", "JPEG XL 图片", "更多图片格式"),
        new(".svg", "SVG · 渲染预览", "设计文件"), new(".psd", "Photoshop · 合成预览", "设计文件"),
        new(".dng", "DNG", "相机 RAW · 预览兼容性待验证"), new(".cr2", "Canon RAW", "相机 RAW · 预览兼容性待验证"), new(".cr3", "Canon RAW", "相机 RAW · 预览兼容性待验证"),
        new(".nef", "Nikon RAW", "相机 RAW · 预览兼容性待验证"), new(".arw", "Sony RAW", "相机 RAW · 预览兼容性待验证"), new(".orf", "Olympus RAW", "相机 RAW · 预览兼容性待验证"), new(".rw2", "Panasonic RAW", "相机 RAW · 预览兼容性待验证")
    };
    public static string[] Normalize(IEnumerable<string> extensions)
    {
        var selected = extensions.Select(e => e.Trim().ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0) throw new ArgumentException("请至少选择一种图片格式。");
        if (selected.Any(e => !PhotoItem.Extensions.Contains(e))) throw new ArgumentException("选择中包含清览尚不支持的格式。");
        return Formats.Where(f => selected.Contains(f.Extension)).Select(f => f.Extension).ToArray();
    }
    public static string OpenCommand(string executable)
    {
        if (!Path.IsPathFullyQualified(executable) || executable.Contains('"') || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请使用清览程序的完整路径。");
        return '"' + Path.GetFullPath(executable) + "\" --open \"%1\"";
    }
    public static string[] ReadRegistered(RegistryKey root)
    {
        using var key = root.OpenSubKey(CapabilitiesPath + @"\FileAssociations");
        return Formats.Where(f => string.Equals(key?.GetValue(f.Extension) as string, ProgId, StringComparison.OrdinalIgnoreCase)).Select(f => f.Extension).ToArray();
    }
    public static string? ReadExecutable(RegistryKey root)
    { using var key = root.OpenSubKey(IntegrationPath); return key?.GetValue("ExecutablePath") as string; }

    // A supplied registry root lets regression tests use a private, disposable subtree.
    // Only candidate registrations are written: extension defaults and UserChoice are never changed.
    public static void Register(RegistryKey root, string executable, IEnumerable<string> extensions, Action? notify = null, Action<int>? afterMutation = null)
    {
        string[] selected = Normalize(extensions); string command = OpenCommand(executable);
        if (!File.Exists(executable)) throw new FileNotFoundException("找不到要关联的清览程序，请从固定位置运行后重试。", executable);
        executable = Path.GetFullPath(executable);
        var journal = new RegistryJournal(root); int mutations = 0;
        void Set(string path, string name, object value, RegistryValueKind kind = RegistryValueKind.String)
        { journal.Set(path, name, value, kind); afterMutation?.Invoke(++mutations); }
        void Delete(string path, string name) { journal.Delete(path, name); afterMutation?.Invoke(++mutations); }
        string image = ClassesPath + "\\" + ProgId;
        try
        {
            Set(image, "", "清览图片"); Set(image, "FriendlyTypeName", "清览图片");
            Set(image + @"\DefaultIcon", "", '"' + executable + "\",0");
            Set(image + @"\shell", "", "open"); Set(image + @"\shell\open", "MultiSelectModel", "Single");
            Set(image + @"\shell\open\command", "", command);
            Set(image + @"\Application", "ApplicationName", "清览");
            Set(image + @"\Application", "ApplicationDescription", "轻盈的本地图片查看器，支持图片墙和 GIF / WebP 动图。");
            Set(image + @"\Application", "ApplicationIcon", '"' + executable + "\",0");
            Set(ApplicationsPath, "FriendlyAppName", "清览");
            Set(ApplicationsPath + @"\DefaultIcon", "", '"' + executable + "\",0");
            Set(ApplicationsPath + @"\shell\open", "MultiSelectModel", "Single");
            Set(ApplicationsPath + @"\shell\open\command", "", command);
            Set(CapabilitiesPath, "ApplicationName", "清览");
            Set(CapabilitiesPath, "ApplicationDescription", "本地图片查看器，支持瀑布流、收藏及 GIF / WebP 动图。");
            Set(CapabilitiesPath, "ApplicationIcon", '"' + executable + "\",0");
            Set(IntegrationPath, "ExecutablePath", executable);
            var wanted = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var format in Formats)
            {
                string openWith = ClassesPath + "\\" + format.Extension + @"\OpenWithProgids";
                if (wanted.Contains(format.Extension))
                {
                    Set(CapabilitiesPath + @"\FileAssociations", format.Extension, ProgId);
                    Set(ApplicationsPath + @"\SupportedTypes", format.Extension, "");
                    Set(openWith, ProgId, Array.Empty<byte>(), RegistryValueKind.None);
                }
                else
                {
                    Delete(CapabilitiesPath + @"\FileAssociations", format.Extension);
                    Delete(ApplicationsPath + @"\SupportedTypes", format.Extension);
                    Delete(openWith, ProgId);
                }
            }
            Set(@"Software\RegisteredApplications", RegisteredName, CapabilitiesPath);
        }
        catch (Exception original)
        {
            try { journal.Rollback(); }
            catch (Exception rollback) { throw new IOException("保存未完成，恢复旧关联时也遇到问题；请重新打开此窗口再保存一次。", new AggregateException(original, rollback)); }
            throw;
        }
        // Notify only after every write has succeeded; tests can replace this with a counter.
        (notify ?? NotifyShell)();
    }
    public static DefaultHandler QueryDefault(string extension)
    { return new(Query(20, extension), Query(4, extension)); }
    private static string? Query(uint kind, string extension)
    {
        uint length = 0; AssocQueryString(0, kind, extension, null, null, ref length);
        if (length is 0 or > 32768) return null;
        var buffer = new StringBuilder((int)length);
        return AssocQueryString(0, kind, extension, null, buffer, ref length) == 0 ? buffer.ToString() : null;
    }
    public static void OpenDefaultSettings() => Process.Start(new ProcessStartInfo(SettingsUri) { UseShellExecute = true });
    private static void NotifyShell() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(uint flags, uint kind, string association, string? extra, StringBuilder? result, ref uint length);
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}

internal sealed class RegistryJournal(RegistryKey root)
{
    private sealed record Previous(string Path, string Name, bool Exists, object? Value, RegistryValueKind Kind);
    private readonly List<Previous> _previous = [];
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _newKeys = new(StringComparer.OrdinalIgnoreCase);
    private void Remember(string path, string name)
    {
        if (!_seen.Add(path + '\0' + name)) return;
        using var key = root.OpenSubKey(path);
        bool exists = key?.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) == true;
        _previous.Add(new(path, name, exists, exists ? key!.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) : null, exists ? key!.GetValueKind(name) : RegistryValueKind.None));
    }
    public void Set(string path, string name, object value, RegistryValueKind kind)
    {
        Remember(path, name);
        string current = "";
        foreach (string segment in path.Split('\\'))
        {
            current = current.Length == 0 ? segment : current + "\\" + segment;
            using var exists = root.OpenSubKey(current);
            if (exists == null) _newKeys.Add(current);
        }
        using var key = root.CreateSubKey(path, true); key.SetValue(name, value, kind);
    }
    public void Delete(string path, string name)
    { Remember(path, name); using var key = root.OpenSubKey(path, true); key?.DeleteValue(name, false); }
    public void Rollback()
    {
        foreach (var prior in _previous.AsEnumerable().Reverse())
        {
            if (prior.Exists) { using var key = root.CreateSubKey(prior.Path, true); key.SetValue(prior.Name, prior.Value!, prior.Kind); }
            else { using var key = root.OpenSubKey(prior.Path, true); key?.DeleteValue(prior.Name, false); }
        }
        foreach (string path in _newKeys.OrderByDescending(p => p.Length))
        {
            bool empty; using (var key = root.OpenSubKey(path)) empty = key != null && key.SubKeyCount == 0 && key.ValueCount == 0;
            if (empty) root.DeleteSubKey(path, false);
        }
    }
}
