using System.IO;

namespace Qinglan;

public static class StartupArguments
{
    public static bool ForceNewWindow(string[] args) =>
        args.Any(a => string.Equals(a, "--new-window", StringComparison.OrdinalIgnoreCase));

    public static string? InitialPath(string[] args)
    {
        var filtered = args.Where(a => !string.Equals(a, "--new-window", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (filtered.Length == 0) return null;
        int index = filtered[0] == "--open" ? 1 : 0;
        if (index >= filtered.Length || string.IsNullOrWhiteSpace(filtered[index]) || filtered[index].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("没有收到有效的图片或文件夹路径，请重新打开图片。");
        return Path.GetFullPath(filtered[index]);
    }
}
