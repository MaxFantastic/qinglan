using System.IO;

namespace Qinglan;

public static class StartupArguments
{
    public static string? InitialPath(string[] args)
    {
        if (args.Length == 0) return null;
        int index = args[0] == "--open" ? 1 : 0;
        if (index >= args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("没有收到有效的图片或文件夹路径，请重新打开图片。");
        return Path.GetFullPath(args[index]);
    }
}
