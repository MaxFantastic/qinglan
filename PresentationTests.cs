using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qinglan;

public static class PresentationTests
{
    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(Path.GetFullPath(output), "data"));
        var results = new List<object>(); bool allPassed = true;
        void Check(string test, bool passed) { results.Add(new { test, passed }); allPassed &= passed; }
        try
        {
            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var items = new[] {
                new PhotoItem { Path = @"C:\Album\Photo10.JPG", Length = 40, Modified = start, DisplayPath = @"Trip\Photo10.JPG" },
                new PhotoItem { Path = @"C:\Album\Photo2.jpeg", Length = 10, Modified = start.AddDays(2) },
                new PhotoItem { Path = @"C:\Album\Photo1.png", Length = 30, Modified = start.AddDays(1) },
                new PhotoItem { Path = @"C:\Album\Motion.gif", Length = 20, Modified = start },
                new PhotoItem { Path = @"C:\Album\Static.webp", Length = 20, Modified = start },
                new PhotoItem { Path = @"C:\Album\Other.avif", Length = 50, Modified = start },
                new PhotoItem { Path = @"C:\Album\Legacy.jfif", Length = 60, Modified = start }
            };
            List<PhotoItem> Q(string search = "", int sort = 0, bool descending = false, int format = 0) => GalleryPresentation.Query(items, search, sort, descending, format);
            Check("natural-name-order-1-2-10", Q("photo").Select(p => p.Name).SequenceEqual(new[] { "Photo1.png", "Photo2.jpeg", "Photo10.JPG" }));
            Check("descending-name-order", Q("PHOTO", descending: true).Select(p => p.Name).SequenceEqual(new[] { "Photo10.JPG", "Photo2.jpeg", "Photo1.png" }));
            Check("trimmed-search-matches-relative-folder", Q(" trip ").Single().Path == items[0].Path);
            Check("jpeg-filter-includes-case-jpeg-and-jfif", Q(format: 1).Count == 3);
            Check("png-filter", Q(format: 2).Single().Path == items[2].Path);
            Check("gif-webp-filter-includes-static-webp", Q(format: 3).Select(p => p.Extension).Order().SequenceEqual(new[] { "GIF", "WEBP" }));
            Check("other-formats-exclude-known-groups", Q(format: 4).Single().Extension == "AVIF");
            Check("search-and-format-intersection", Q("Photo", format: 1).Count == 2 && Q("no match").Count == 0);
            Check("date-sorting-both-directions", Q(sort: 1).Last() == items[1] && Q(sort: 1, descending: true).First() == items[1]);
            Check("size-sorting-both-directions", Q(sort: 2).First() == items[1] && Q(sort: 2, descending: true).First() == items[6]);
            Check("ties-use-stable-natural-name-order", Q(sort: 2).Where(p => p.Length == 20).Select(p => p.Name).SequenceEqual(new[] { "Motion.gif", "Static.webp" }));
            Check("query-leaves-input-order-intact", items[0].Name == "Photo10.JPG" && items[1].Name == "Photo2.jpeg");
            Check("visible-photo-does-not-jump", GalleryPresentation.KeepVisible(new Rect(0, 150, 100, 100), 100, 500) == 100);
            Check("next-photo-below-viewport-scrolls-into-view", GalleryPresentation.KeepVisible(new Rect(0, 700, 100, 100), 100, 500) == 300);
            Check("previous-photo-above-viewport-scrolls-into-view", GalleryPresentation.KeepVisible(new Rect(0, 50, 100, 100), 100, 500) == 50);
            Check("tall-photo-aligns-to-top", GalleryPresentation.KeepVisible(new Rect(0, 700, 100, 800), 100, 500) == 700);
            Check("readable-file-sizes", GalleryPresentation.Bytes(0) == "0 B" && GalleryPresentation.Bytes(1536) == "1.5 KB" && GalleryPresentation.Bytes(1048576) == "1 MB");
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(Path.Combine(AppPaths.Root, "settings.json"), "{\"Dark\":true,\"TileWidth\":180,\"Folders\":[\"C:\\\\Album\"]}");
            var settings = UserSettings.Load();
            Check("previous-version-settings-remain-compatible", settings.Dark && settings.TileWidth == 180 && !settings.Square && !settings.ShowNames && settings.Sort == 0 && !settings.SortDescending);
            settings.Square = true; settings.ShowNames = true; settings.Sort = 2; settings.SortDescending = true; settings.Save();
            var restored = UserSettings.Load();
            Check("layout-name-and-sort-preferences-persist", restored.Square && restored.ShowNames && restored.Sort == 2 && restored.SortDescending && restored.Dark && restored.TileWidth == 180);
            var bitmap = BitmapSource.Create(100, 80, 96, 96, PixelFormats.Pbgra32, null, new byte[100 * 80 * 4], 400); bitmap.Freeze();
            var view = new ZoomImageView(); view.Measure(new Size(900, 700)); view.Arrange(new Rect(0, 0, 900, 700));
            view.SetImage(bitmap, 4000, 3000); view.Rotate(); view.Zoom(1.5); view.ActualSize();
            Check("actual-size-keeps-rotation-and-centers", Math.Abs(view.ZoomPercent - 100) < .001 && view.Rotation == 90 && view.PanOffset == default);
            view.UpgradeImage(bitmap, 4000, 3000);
            Check("detail-upgrade-keeps-actual-size", Math.Abs(view.ZoomPercent - 100) < .001 && view.Rotation == 90 && !view.IsOpening);
            view.Fit(); Check("fit-after-actual-size", view.ZoomPercent < 100 && view.ZoomPercent > 0 && view.Rotation == 90);
            view.SetImage(bitmap, 3000, 2000); Check("navigation-resets-view-without-open-animation", view.Rotation == 0 && !view.IsOpening && view.ZoomPercent < 100);
        }
        catch (Exception ex) { results.Add(new { test = "presentation-regression", passed = false, error = ex.ToString() }); allPassed = false; }
        File.WriteAllText(Path.Combine(output, "presentation-test-report.json"), JsonSerializer.Serialize(new { version = "0.5.1", allPassed, tests = results }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
}
