using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Qinglan;

// Constructs and measures our own view without showing a desktop window.
public static class LayoutTests
{
    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(Path.GetFullPath(output), "data"));
        var results = new List<object>(); bool allPassed = true;
        void Check(string test, bool passed) { results.Add(new { test, passed }); allPassed &= passed; }
        try
        {
            var settings = new UserSettings();
            for (int i = 0; i < 6; i++) { string folder = Path.Combine(output, $"recent-{i}"); Directory.CreateDirectory(folder); settings.Folders.Add(folder); }
            settings.Save();
            var window = new MainWindow(null);
            try
            {
                var root = (Grid)window.FindName("Root");
                var recursive = (CheckBox)window.FindName("RecursiveBox");
                var names = (CheckBox)window.FindName("NamesBox");
                var favorites = (Button)window.FindName("FavoritesButton");
                Check("main-view-xaml-and-resources-construct", root != null && recursive != null && favorites != null);
                Check("sliders-allow-keyboard-focus", ((Slider)window.FindName("SizeSlider")).Focusable && ((Slider)window.FindName("AnimationSeek")).Focusable);
                foreach (int width in new[] { 980, 1280 })
                {
                    ((FrameworkElement)window.FindName("FilterPanel")).Visibility = Visibility.Visible;
                    root!.Measure(new Size(width, 800)); root.Arrange(new Rect(0, 0, width, 800)); root.UpdateLayout();
                    Rect Bounds(FrameworkElement view) => view.TransformToAncestor(root).TransformBounds(new Rect(view.RenderSize));
                    var a = Bounds(recursive!); var b = Bounds(names);
                    var format = Bounds((ComboBox)window.FindName("FormatBox"));
                    Check($"gallery-filters-no-overlap-{width}", a.Width > 0 && b.Width > 0 && format.Right <= a.Left && a.Right <= b.Left && b.Right <= width);
                    var search = Bounds((TextBox)window.FindName("SearchBox")); var heading = Bounds((TextBlock)window.FindName("Heading"));
                    var open = Bounds((Button)window.FindName("OpenFolderButton"));
                    Check($"gallery-header-no-overlap-{width}", heading.Width >= 160 && heading.Right <= search.Left && search.Right <= open.Left && open.Right <= width);
                    var sort = Bounds((ComboBox)window.FindName("SortBox")); var direction = Bounds((Button)window.FindName("SortDirectionButton"));
                    var filters = Bounds((Button)window.FindName("FilterButton")); var size = Bounds((Slider)window.FindName("SizeSlider"));
                    Check($"gallery-toolbar-no-overlap-{width}", sort.Right <= direction.Left && direction.Right <= filters.Left && filters.Right <= size.Left && size.Right <= width);
                    var preview = (Grid)window.FindName("Preview"); preview.Visibility = Visibility.Visible;
                    root.Measure(new Size(width, 800)); root.Arrange(new Rect(0, 0, width, 800)); root.UpdateLayout();
                    var star = Bounds((Button)window.FindName("FavoriteButton")); var file = Bounds((TextBlock)window.FindName("PreviewName"));
                    Check($"preview-header-no-overlap-{width}", file.Width >= 160 && file.Right <= star.Left && star.Right <= width);
                    ((TextBlock)window.FindName("PreviewCount")).Text = "99999 / 100000";
                    root.Measure(new Size(width, 800)); root.Arrange(new Rect(0, 0, width, 800)); root.UpdateLayout();
                    var tools = Bounds((Border)window.FindName("PreviewTools"));
                    Check($"preview-tools-fit-window-{width}", tools.Left >= 0 && tools.Right <= width);
                    var info = (Border)window.FindName("InfoPanel"); info.Visibility = Visibility.Visible;
                    ((FrameworkElement)window.FindName("ExifSection")).Visibility = Visibility.Visible;
                    ((FrameworkElement)window.FindName("InfoCameraRow")).Visibility = Visibility.Visible;
                    ((TextBlock)window.FindName("InfoCamera")).Text = "Nikon Z8";
                    root.Measure(new Size(width, 800)); root.Arrange(new Rect(0, 0, width, 800)); root.UpdateLayout();
                    var zoom = Bounds((ZoomImageView)window.FindName("ZoomView")); var infoBounds = Bounds(info);
                    Check($"info-panel-keeps-image-space-{width}", zoom.Width >= 600 && zoom.Right <= infoBounds.Left && infoBounds.Right <= width);
                    ((FrameworkElement)window.FindName("ExifSection")).Visibility = Visibility.Collapsed;
                    info.Visibility = Visibility.Collapsed;
                    var filmstrip = (Border)window.FindName("FilmstripHost"); filmstrip.Visibility = Visibility.Visible;
                    root.Measure(new Size(width, 800)); root.Arrange(new Rect(0, 0, width, 800)); root.UpdateLayout();
                    var filmstripBounds = Bounds(filmstrip);
                    var toolsWithFilm = Bounds((Border)window.FindName("PreviewTools"));
                    Check($"filmstrip-fits-above-tools-{width}", filmstripBounds.Width >= 200 && filmstripBounds.Bottom <= toolsWithFilm.Top && toolsWithFilm.Right <= width);
                    filmstrip.Visibility = Visibility.Collapsed;
                    var animation = (Border)window.FindName("AnimationBar"); animation.Visibility = Visibility.Visible;
                    ((TextBlock)window.FindName("AnimationFrameText")).Text = "600 / 600 帧";
                    ((TextBlock)window.FindName("AnimationTime")).Text = "2796:12:33 / 2796:12:33";
                    ((TextBlock)window.FindName("AnimationLoopText")).Text = "第 65536/65536 遍";
                    root.Measure(new Size(width, 800)); root.Arrange(new Rect(0, 0, width, 800)); root.UpdateLayout();
                    var seek = Bounds((Slider)window.FindName("AnimationSeek")); var speed = Bounds((ComboBox)window.FindName("AnimationSpeed"));
                    var loop = Bounds((TextBlock)window.FindName("AnimationLoopText"));
                    Check($"animation-toolbar-no-overlap-{width}", seek.Width >= 120 && seek.Right <= speed.Left && loop.Right <= Bounds(animation).Right);
                    animation.Visibility = Visibility.Collapsed;
                    preview.Visibility = Visibility.Collapsed;
                }
                root!.Measure(new Size(980, 620)); root.Arrange(new Rect(0, 0, 980, 620)); root.UpdateLayout();
                Rect AtRoot(FrameworkElement view) => view.TransformToAncestor(root).TransformBounds(new Rect(view.RenderSize));
                var recent = AtRoot((ScrollViewer)window.FindName("RecentScroll"));
                var association = (Button)window.FindName("AssociationsButton"); var footer = (StackPanel)association.Parent;
                Check("association-entry-and-recent-folders-fit-minimum-window-height", recent.Bottom <= AtRoot((FrameworkElement)footer.Children[0]).Top && AtRoot(footer).Bottom <= 620);
            }
            finally { window.Close(); }
        }
        catch (Exception ex) { results.Add(new { test = "view-layout", passed = false, error = ex.ToString() }); allPassed = false; }
        File.WriteAllText(Path.Combine(output, "layout-test-report.json"), JsonSerializer.Serialize(new { version = "0.7.0", allPassed, tests = results, scope = "仅在内存中构造和测量本程序界面，未显示窗口；不能替代实际桌面交互验收。" }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
}

