using System.Globalization;
using System.Windows;

namespace Qinglan;

public static class GalleryPresentation
{
    public static List<PhotoItem> Query(IEnumerable<PhotoItem> source, string search, int sort, bool descending, int format)
    {
        search = search.Trim();
        var list = source.Where(p => MatchesFormat(p.Extension, format) &&
            (p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || (p.DisplayPath?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)));
        IOrderedEnumerable<PhotoItem> ordered = sort switch
        {
            1 => descending ? list.OrderByDescending(p => p.Modified) : list.OrderBy(p => p.Modified),
            2 => descending ? list.OrderByDescending(p => p.Length) : list.OrderBy(p => p.Length),
            _ => descending ? list.OrderByDescending(p => p.Name, NaturalSort.Instance) : list.OrderBy(p => p.Name, NaturalSort.Instance)
        };
        return ordered.ThenBy(p => p.Name, NaturalSort.Instance).ThenBy(p => p.Path, NaturalSort.Instance).ToList();
    }
    public static bool MatchesFormat(string extension, int format)
    {
        extension = extension.ToUpperInvariant();
        bool jpeg = extension is "JPG" or "JPEG" or "JFIF", png = extension == "PNG", motion = extension is "GIF" or "WEBP";
        return format switch { 1 => jpeg, 2 => png, 3 => motion, 4 => !jpeg && !png && !motion, _ => true };
    }
    public static double KeepVisible(Rect bounds, double offset, double viewport)
    {
        viewport = Math.Max(1, viewport);
        if (bounds.Height >= viewport || bounds.Top < offset) return Math.Max(0, bounds.Top);
        return bounds.Bottom > offset + viewport ? Math.Max(0, bounds.Bottom - viewport) : Math.Max(0, offset);
    }
    public static int NextIndexAfterRemoval(int removedIndex, int remainingCount) =>
        remainingCount <= 0 ? -1 : Math.Clamp(removedIndex, 0, remainingCount - 1);
    public static string Bytes(long value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"]; double size = Math.Max(0, value); int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return size.ToString(unit == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
