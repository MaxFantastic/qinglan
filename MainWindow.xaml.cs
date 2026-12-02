using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Qinglan;

public partial class MainWindow : Window
{
    private readonly ThumbnailService _images = new();
    private readonly PreviewService _previews = new();
    private List<PhotoItem> _all = [];
    private List<PhotoItem> _visible = [];
    private string? _folder;
    private CancellationTokenSource _folderCts = new(), _thumbCts = new();
    private CancellationTokenSource _previewCts = new(), _neighborCts = new(), _detailCts = new();
    private readonly DispatcherTimer _detailTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private int _basePreviewEdge = PreviewService.DefaultEdge, _navigationDirection = 1;
    private readonly ThumbnailWorkSet _pending = new();
    private readonly DispatcherTimer _thumbTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly UserSettings _settings = UserSettings.Load();
    private bool _closed, _dark;
    private int _folderVersion, _previewVersion, _previewIndex, _previewReadyVersion;
    private double _returnOffset;
    private bool _fullScreen;
    private WindowState _oldWindowState;
    private WindowStyle _oldWindowStyle;
    private readonly string? _initial;

    public MainWindow(string? initial)
    {
        _initial = initial;
        InitializeComponent();
        // Point seeking consumes mouse input inside Slider; also receive handled events to establish keyboard focus.
        SizeSlider.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(Slider_PreviewMouseDown), true);
        AnimationSeek.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(Slider_PreviewMouseDown), true);
        Width = Math.Min(1280, SystemParameters.WorkArea.Width * .94);
        Height = Math.Max(MinHeight, Math.Min(850, SystemParameters.WorkArea.Height * .94));
        _dark = _settings.Dark;
        SizeSlider.Value = Math.Clamp(_settings.TileWidth, 120, 390);
        Wall.PreferredWidth = SizeSlider.Value;
        InitializePresentation();
        Wall.OpenRequested += item => _ = OpenPreviewAsync(_visible.IndexOf(item), true);
        Wall.SelectionChanged += SelectionChanged;
        Wall.ContextRequested += item => OpenPhotoMenu(item, Wall, true);
        Wall.ViewChanged += () => { if (!_closed && !_thumbTimer.IsEnabled) _thumbTimer.Start(); };
        ZoomView.ZoomChanged += percent => ZoomText.Text = percent > 0 ? $"{percent:0}%" : "—";
        ZoomView.ViewChanged += () => { _detailTimer.Stop(); if (!_closed && Preview.Visibility == Visibility.Visible) _detailTimer.Start(); };
        _detailTimer.Tick += async (_, _) => { _detailTimer.Stop(); await RefineZoomAsync(); };
        _thumbTimer.Tick += (_, _) => { _thumbTimer.Stop(); RequestThumbnails(); };
        _layoutTimer.Tick += (_, _) => { _layoutTimer.Stop(); Reflow(); };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ApplyFilter(resetScroll: true); };
        ApplyTheme(); RefreshRecent();
        InitializeLibraryFeatures();
        InitializeAnimationFeatures();
        Loaded += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_initial)) await OpenPathAsync(_initial);
            else if (_settings.Folders.FirstOrDefault(Directory.Exists) is { } recent) await OpenFolderAsync(recent);
            else if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "示例图片"))) await OpenFolderAsync(Path.Combine(AppContext.BaseDirectory, "示例图片"));
        };
        Closed += (_, _) =>
        {
            _closed = true; _folderCts.Cancel(); _thumbCts.Cancel();
            _previewCts.Cancel(); _detailCts.Cancel(); _neighborCts.Cancel(); _detailTimer.Stop();
            _thumbTimer.Stop(); _layoutTimer.Stop(); _searchTimer.Stop(); _images.Dispose(); _previews.Dispose();
            _toastTimer.Stop();
            StopAnimation();
            _settings.Dark = _dark; _settings.TileWidth = SizeSlider.Value; _settings.Square = Wall.Square;
            _settings.ShowNames = Wall.ShowNames; _settings.Sort = SortBox.SelectedIndex; _settings.SortDescending = _sortDescending; _settings.Save();
        };
        Scroller.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) SizeSlider.Value = Math.Clamp(SizeSlider.Value + Math.Sign(e.Delta) * 20, 120, 390);
            else Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta * .8);
            e.Handled = true;
        };
    }
    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_fileOperationBusy) { ShowToast("正在处理文件，请稍候。"); return; }
        var dialog = new OpenFolderDialog { Title = "选择图片文件夹", Multiselect = false };
        if (_folder != null) dialog.InitialDirectory = _folder;
        if (dialog.ShowDialog(this) == true) await OpenFolderAsync(dialog.FolderName);
    }
    private async void OpenImage_Click(object sender, RoutedEventArgs e)
    {
        if (_fileOperationBusy) { ShowToast("正在处理文件，请稍候。"); return; }
        var dialog = new OpenFileDialog { Title = "打开图片", Filter = "图片文件|*.jpg;*.jpeg;*.jfif;*.png;*.webp;*.gif;*.bmp;*.tif;*.tiff;*.ico;*.heic;*.heif;*.avif;*.jxl;*.svg;*.psd;*.dng;*.cr2;*.cr3;*.nef;*.arw;*.orf;*.rw2|所有文件|*.*" };
        if (dialog.ShowDialog(this) == true) await OpenPathAsync(dialog.FileName);
    }
    private async Task OpenPathAsync(string path)
    {
        if (Directory.Exists(path)) await OpenFolderAsync(path);
        else if (File.Exists(path))
        {
            SearchBox.Clear();
            FormatBox.SelectedIndex = 0;
            await OpenFolderAsync(Path.GetDirectoryName(Path.GetFullPath(path))!, path);
            int index = _visible.FindIndex(p => p.Path.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            if (index >= 0) await OpenPreviewAsync(index);
        }
        else ShowToast("找不到这个图片或文件夹。它可能已被移动，请重新选择。");
    }
    private Task OpenFolderAsync(string folder, string? includeFile = null) => LoadLibraryAsync(folder, false, false, null, includeFile);
    private void ApplyFilter(string? selectedPath = null, bool resetScroll = false)
    {
        if (!IsLoaded) return;
        selectedPath ??= Wall.SelectedIndex >= 0 && Wall.SelectedIndex < _visible.Count ? _visible[Wall.SelectedIndex].Path : null;
        _visible = GalleryPresentation.Query(_all, SearchBox.Text, SortBox.SelectedIndex, _sortDescending, FormatBox.SelectedIndex); Wall.Items = _visible;
        Wall.Select(selectedPath == null ? -1 : _visible.FindIndex(p => p.Path.Equals(selectedPath, StringComparison.OrdinalIgnoreCase))); Reflow();
        if (resetScroll) Scroller.ScrollToTop();
        EmptyState.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = _all.Count == 0 ? (_favoritesView ? "还没有可显示的收藏" : "这个文件夹里还没有图片") : "没有匹配的图片";
        EmptyDescription.Text = _all.Count == 0 ? (_favoritesView ? "把喜欢的照片收藏在一起。暂时离线的记录会保留。" : "打开其他文件夹，或在筛选中包含子文件夹。") : "试试其他名称，或清除格式与搜索筛选。";
        EmptyOpenButton.Visibility = _all.Count == 0 && !_favoritesView ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }
    private void Reflow()
    {
        if (_closed || Wall.ActualWidth < 1) return;
        var anchor = Wall.CaptureAnchor(Scroller.VerticalOffset);
        Wall.PreferredWidth = SizeSlider.Value; Wall.Rebuild();
        if (anchor != null) Scroller.ScrollToVerticalOffset(Wall.RestoreAnchor(anchor));
    }
    private void Scroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        Wall.SetViewport(Scroller.VerticalOffset, Scroller.ViewportHeight);
    }
    private void RequestThumbnails()
    {
        if (_closed || _isLoading || _fileOperationBusy || Preview.Visibility == Visibility.Visible) return;
        if (_thumbCts.IsCancellationRequested) _thumbCts = new();
        var token = _thumbCts.Token;
        var wanted = ThumbnailWorkSet.Prioritize(Wall.Layout.Query(Math.Max(0, Wall.Offset - Wall.ViewHeight * .25), Wall.Offset + Wall.ViewHeight * 1.5), Wall.Offset, Wall.ViewHeight)
            .Take(48).Where(e => e.Item.Error == null && Wall.Images.Get(e.Item.Path) == null).Select(e => e.Item).ToArray();
        int edge = SizeSlider.Value * VisualTreeHelper.GetDpi(Wall).DpiScaleX > 384 ? 640 : 384;
        foreach (var job in _pending.Update(wanted, _folderVersion, edge, token)) _ = LoadThumbnailAsync(job);
        UpdateStatus();
    }
    private async Task LoadThumbnailAsync(ThumbnailJob job)
    {
        var item = job.Item; int folderVersion = job.Version; var token = job.Token;
        try
        {
            var result = await _images.LoadAsync(item, job.Edge, token);
            token.ThrowIfCancellationRequested();
            if (_closed || folderVersion != _folderVersion) return;
            Wall.Images.Put(item.Path, result.Bitmap);
            if (item.Width != result.Width || item.Height != result.Height)
            { item.Width = result.Width; item.Height = result.Height; if (!_layoutTimer.IsEnabled) _layoutTimer.Start(); }
            Wall.InvalidateVisual();
        }
        catch (OperationCanceledException) { }
        catch { if (folderVersion == _folderVersion) item.Error = "无法生成预览"; }
        finally
        {
            bool canceled = token.IsCancellationRequested;
            bool current = _pending.Complete(job);
            if (!_closed && current && folderVersion == _folderVersion)
            {
                UpdateStatus();
                if (canceled && !_thumbTimer.IsEnabled) _thumbTimer.Start();
            }
        }
    }
    private void SelectionChanged(int index)
    {
        if (index < 0 || index >= Wall.Layout.Entries.Count) return;
        var rect = Wall.Layout.Entries[index].Bounds;
        Scroller.ScrollToVerticalOffset(GalleryPresentation.KeepVisible(rect, Scroller.VerticalOffset, Scroller.ViewportHeight));
    }
    private async Task OpenPreviewAsync(int index, bool fromGallery = false)
    {
        if (index < 0 || index >= _visible.Count || _closed || _isLoading || _fileOperationBusy) return;
        bool entering = Preview.Visibility != Visibility.Visible;
        if (!entering && index == _previewIndex) return;
        _navigationDirection = entering ? 1 : index < _previewIndex ? -1 : 1;
        StopAnimation();
        Rect? origin = null;
        if (entering)
        {
            _returnOffset = Scroller.VerticalOffset;
            var tile = Wall.Layout.Entries.FirstOrDefault(e => e.Item == _visible[index]);
            if (fromGallery && tile != null && tile.Bounds.Bottom > _returnOffset && tile.Bounds.Top < _returnOffset + Scroller.ViewportHeight)
                origin = Wall.TransformToVisual(Root).TransformBounds(tile.Bounds);
        }
        _detailTimer.Stop(); _detailCts.Cancel(); _neighborCts.Cancel(); _previewCts.Cancel(); _previewCts = new();
        var token = _previewCts.Token;
        _thumbCts.Cancel(); Preview.Visibility = Visibility.Visible; _previewIndex = index;
        Wall.Select(index);
        var item = _visible[index]; var version = ++_previewVersion;
        PreviewName.Text = item.Name; PreviewCount.Text = $"{index + 1} / {_visible.Count}";
        PreviewName.ToolTip = item.Path; UpdateFavoriteButton(item);
        UpdateInfoPanel(item);
        PreviewDetail.Text = item.Width > 0 ? $"{item.Width:N0} × {item.Height:N0}  ·  {item.Extension}" : item.Extension;
        // Settle the preview viewport before the first render, so the very first frame is the tile-sized image.
        Preview.UpdateLayout();
        double dpi = VisualTreeHelper.GetDpi(ZoomView).DpiScaleX;
        double fitPixels = Math.Max(ZoomView.ActualWidth, ZoomView.ActualHeight) * dpi;
        if (item.Width > 0 && item.Height > 0)
        {
            double fit = Math.Min(Math.Max(1, ZoomView.ActualWidth - 48) / item.Width, Math.Max(1, ZoomView.ActualHeight - 32) / item.Height);
            fitPixels = Math.Max(item.Width, item.Height) * fit * dpi;
        }
        _basePreviewEdge = Math.Min(2560, PreviewService.Resolution(fitPixels));
        var cached = _previews.TryGet(item, _basePreviewEdge); var available = cached ?? _previews.TryGet(item, 0);
        var thumb = Wall.Images.Get(item.Path);
        ZoomView.SetImage(entering ? thumb ?? available?.Bitmap : available?.Bitmap ?? thumb, available?.Width ?? item.Width, available?.Height ?? item.Height); ZoomView.Focus();
        PreviewNotice.Text = ""; PreviewLoadingHint.Text = "正在细化画面…"; PreviewLoadingHint.Visibility = Visibility.Collapsed;
        if (entering && origin != null && thumb != null)
        {
            var relative = Root.TransformToVisual(ZoomView).TransformBounds(origin.Value);
            ZoomView.BeginOpen(relative);
        }
        if (cached != null)
        {
            ZoomView.UpgradeImage(cached.Bitmap, cached.Width, cached.Height);
            ShowPreviewDetails(item, cached, version); ScheduleNeighbors(index, version); _ = StartAnimationAsync(item, version, token); return;
        }
        _ = ShowLoadingHintAsync(version, token);
        try
        {
            var result = await _previews.LoadAsync(item, token, _basePreviewEdge);
            if (_closed || version != _previewVersion || Preview.Visibility != Visibility.Visible) return;
            ZoomView.UpgradeImage(result.Bitmap, result.Width, result.Height);
            ShowPreviewDetails(item, result, version); ScheduleNeighbors(index, version);
            _ = StartAnimationAsync(item, version, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closed && version == _previewVersion)
            { _previewReadyVersion = version; PreviewLoadingHint.Visibility = Visibility.Collapsed; PreviewNotice.Text = ex.Message + "\n你可以继续切换其他图片。"; }
        }
    }
    private void ShowPreviewDetails(PhotoItem item, PreviewFrame frame, int version)
    {
        item.Width = frame.Width; item.Height = frame.Height; _previewReadyVersion = version;
        var note = item.Extension is "TIFF" or "TIF" or "ICO" or "PSD" ? "  ·  首帧 / 合成预览" : "";
        PreviewDetail.Text = $"{frame.Width:N0} × {frame.Height:N0}  ·  {item.Extension}{note}";
        PreviewLoadingHint.Visibility = Visibility.Collapsed; PreviewNotice.Text = "";
        UpdateInfoPanel(item);
    }
    private async Task ShowLoadingHintAsync(int version, CancellationToken token)
    {
        try
        {
            await Task.Delay(500, token);
            if (!_closed && version == _previewVersion && _previewReadyVersion != version && ZoomView.CurrentImage == null)
                PreviewLoadingHint.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { }
    }
    private void ScheduleNeighbors(int index, int version)
    {
        _neighborCts.Cancel(); _neighborCts = new();
        if (AnimationProbe.Candidate(_visible[index].Path)) return;
        var neighbors = new[] { index + _navigationDirection }.Where(i => i >= 0 && i < _visible.Count).Select(i => _visible[i]).Where(p => !AnimationProbe.Candidate(p.Path)).ToArray();
        _ = WarmNeighborsAsync(neighbors, version, _neighborCts.Token);
    }
    private async Task WarmNeighborsAsync(PhotoItem[] neighbors, int version, CancellationToken token)
    {
        try
        {
            await Task.Delay(350, token);
            foreach (var neighbor in neighbors)
            {
                token.ThrowIfCancellationRequested();
                if (_closed || version != _previewVersion) return;
                try { await _previews.LoadAsync(neighbor, token, Math.Min(1280, _basePreviewEdge)); } catch (OperationCanceledException) { throw; } catch { }
            }
        }
        catch (OperationCanceledException) { }
    }
    private async Task RefineZoomAsync()
    {
        if (_closed || Preview.Visibility != Visibility.Visible || _previewReadyVersion != _previewVersion || _visible.ElementAtOrDefault(_previewIndex) is not { } item || AnimationProbe.Candidate(item.Path) || ZoomView.CurrentImage == null) return;
        int desired = PreviewService.Resolution(Math.Max(item.Width, item.Height) * ZoomView.ZoomPercent / 100 * VisualTreeHelper.GetDpi(ZoomView).DpiScaleX);
        if (Math.Max(ZoomView.CurrentImage.PixelWidth, ZoomView.CurrentImage.PixelHeight) >= Math.Min(desired, Math.Max(item.Width, item.Height))) return;
        _detailCts.Cancel(); _detailCts = CancellationTokenSource.CreateLinkedTokenSource(_previewCts.Token); _neighborCts.Cancel();
        int version = _previewVersion; var token = _detailCts.Token;
        try
        {
            var frame = await _previews.LoadAsync(item, token, desired);
            if (_closed || token.IsCancellationRequested || version != _previewVersion || Preview.Visibility != Visibility.Visible) return;
            ZoomView.UpgradeImage(frame.Bitmap, frame.Width, frame.Height);
        }
        catch (OperationCanceledException) { }
        catch { /* Keep the already visible image when an optional detail upgrade fails. */ }
    }
    private void BackToGallery()
    {
        if (Preview.Visibility != Visibility.Visible) return;
        StopAnimation();
        if (_fullScreen) ToggleFullScreen();
        _previewCts.Cancel(); _neighborCts.Cancel(); _detailCts.Cancel(); _detailTimer.Stop();
        ++_previewVersion; Preview.Visibility = Visibility.Collapsed; ZoomView.SetImage(null);
        _previews.Clear();
        Reflow();
        var entry = Wall.Layout.Entries.FirstOrDefault(e => e.Index == _previewIndex);
        if (entry != null) _returnOffset = GalleryPresentation.KeepVisible(entry.Bounds, _returnOffset, Scroller.ViewportHeight);
        Scroller.ScrollToVerticalOffset(_returnOffset); Wall.Select(_previewIndex); Wall.Focus(); RequestThumbnails();
    }
    private void RefreshRecent()
    {
        RecentFolders.Children.Clear();
        foreach (string folder in _settings.Folders.Where(Directory.Exists).Take(5))
        {
            var name = new DirectoryInfo(folder).Name;
            var content = new Grid(); content.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); content.ColumnDefinitions.Add(new());
            content.Children.Add(new System.Windows.Shapes.Path { Data = (Geometry)Resources["IconFolder"], Width = 15, Height = 15, Stretch = Stretch.Uniform, StrokeThickness = 1.4, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            ((System.Windows.Shapes.Path)content.Children[0]).SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "MutedBrush");
            var label = new TextBlock { Text = name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1); content.Children.Add(label);
            var button = new Button { Content = content, Style = (Style)Resources["NavButton"], Height = 38, ToolTip = folder, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Click += async (_, _) => await OpenFolderAsync(folder); RecentFolders.Children.Add(button);
        }
    }
    private void ApplyTheme()
    {
        string[] keys = ["PageBrush", "SurfaceBrush", "InkBrush", "MutedBrush", "LineBrush", "ChipBrush", "PlaceholderBrush", "SidebarBrush", "SelectionBrush", "BlueBrush"];
        string[] colors = _dark ? ["#18191D", "#24262C", "#F5F5F7", "#9A9FAA", "#34363D", "#292C33", "#292C32", "#1D1E23", "#243A56", "#469FFF"] : ["#FAFAFC", "#FFFFFF", "#1D1D1F", "#7D818B", "#E5E7EC", "#EEEFF3", "#EDEEF2", "#F3F4F7", "#E5EFFF", "#007AFF"];
        for (int i = 0; i < keys.Length; i++) Resources[keys[i]] = (SolidColorBrush)new BrushConverter().ConvertFrom(colors[i])!;
        Wall.Placeholder = (Brush)Resources["PlaceholderBrush"]; Wall.ForegroundBrush = (Brush)Resources["MutedBrush"]; Wall.InvalidateVisual();
        ThemeButton.Content = _dark ? "浅色外观" : "深色外观";
        UpdateModeButtons(); UpdateLibraryNavigation(); UpdateFilterCaption();
    }
    private void UpdateModeButtons()
    {
        MasonryButton.Background = Wall.Square ? Brushes.Transparent : (Brush)Resources["SurfaceBrush"];
        SquareButton.Background = Wall.Square ? (Brush)Resources["SurfaceBrush"] : Brushes.Transparent;
    }
    private void Masonry_Click(object sender, RoutedEventArgs e) { Wall.Square = false; UpdateModeButtons(); Reflow(); }
    private void Square_Click(object sender, RoutedEventArgs e) { Wall.Square = true; UpdateModeButtons(); Reflow(); }
    private void Names_Changed(object sender, RoutedEventArgs e) { if (Wall == null) return; Wall.ShowNames = NamesBox.IsChecked == true; Wall.InvalidateVisual(); }
    private void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!IsLoaded) return; _layoutTimer.Stop(); _layoutTimer.Start(); }
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (!IsLoaded) return; UpdateFilterCaption(); _searchTimer.Stop(); _searchTimer.Start(); }
    private void Sort_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded) { _sortDescending = SortBox.SelectedIndex != 0; UpdateSortDirection(); ApplyFilter(resetScroll: true); } }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshLibraryAsync();
    private async void Gallery_Click(object sender, RoutedEventArgs e)
    {
        if (_fileOperationBusy) return;
        if (_favoritesView && _folder != null) { SearchBox.Clear(); await OpenFolderAsync(_folder); }
        else BackToGallery();
    }
    private void Back_Click(object sender, RoutedEventArgs e) => BackToGallery();
    private async void Previous_Click(object sender, RoutedEventArgs e) => await OpenPreviewAsync(Math.Max(0, _previewIndex - 1));
    private async void Next_Click(object sender, RoutedEventArgs e) => await OpenPreviewAsync(Math.Min(_visible.Count - 1, _previewIndex + 1));
    private void Fit_Click(object sender, RoutedEventArgs e) => ZoomView.Fit();
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomView.Zoom(1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomView.Zoom(.8);
    private void Rotate_Click(object sender, RoutedEventArgs e) => ZoomView.Rotate();
    private void Theme_Click(object sender, RoutedEventArgs e) { _dark = !_dark; ApplyTheme(); }
    private void FullScreen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();
    private void ToggleFullScreen()
    {
        if (!_fullScreen) { _oldWindowState = WindowState; _oldWindowStyle = WindowStyle; WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized; _fullScreen = true; }
        else { WindowStyle = _oldWindowStyle; WindowState = _oldWindowState; _fullScreen = false; }
    }
    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (HandlePresentationShortcut(e)) { e.Handled = true; return; }
        if (await HandleLibraryShortcutAsync(e)) { e.Handled = true; return; }
        bool editing = IsPresentationInput(e.OriginalSource as DependencyObject);
        if (!editing && HandleAnimationShortcut(e)) { e.Handled = true; return; }
        if (editing && e.Key != Key.F11 && e.Key != Key.F5 && !(e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)) return;
        if (e.Key == Key.F11) { ToggleFullScreen(); e.Handled = true; }
        else if (e.Key == Key.Escape) { if (_fullScreen) ToggleFullScreen(); else BackToGallery(); e.Handled = true; }
        else if (Preview.Visibility == Visibility.Visible && e.Key is Key.Left or Key.Right)
        { await OpenPreviewAsync(Math.Clamp(_previewIndex + (e.Key == Key.Left ? -1 : 1), 0, _visible.Count - 1)); e.Handled = true; }
        else if (e.Key == Key.F5) { await RefreshLibraryAsync(); e.Handled = true; }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { OpenFolder_Click(this, e); e.Handled = true; }
    }
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_fileOperationBusy) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) await OpenPathAsync(paths[0]);
    }
    private void Help_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "清览 · 第四版 0.5.1\n\n双击图片 / Enter：查看大图\nCtrl + F：搜索名称或子文件夹\n0：适应窗口　1：100% 查看　I：信息侧栏\n右键 / Shift + F10：图片操作\nF：收藏 / 取消收藏\nF2：重命名（保留扩展名）\nDelete：移到回收站（先确认）\nCtrl + C：复制图片文件\nCtrl + Shift + C：复制完整路径\nAlt + Enter：图片信息\nCtrl + O：打开文件夹　F5：刷新\nCtrl + 滚轮：调整图片墙大小\nEsc：清空搜索或返回图片墙　F11：全屏\n\n左侧“图片格式关联”可单独勾选 23 种格式，添加到“打开方式”，再由 Windows 设置完成默认应用选择。移动或更换程序位置后重新保存关联。\n\n工具栏支持名称、日期、大小排序，箭头切换升降序。“筛选”内可选择图片格式、包含子文件夹或显示文件名；“清除筛选”清除格式与搜索条件。\nGIF / WebP 支持播放、暂停、逐帧、定位和倍速：空格播放/暂停，[ 和 ] 逐帧。多页文件预览第一页，RAW 尚待相机样本验证。\n打开大图时从缩略图展开，切换前后图片不重复弹出。静态图按窗口准备，放大后细化至最长边 4096；动图根据帧缓存预算自适应。1:1 表示原图像素的逻辑显示比例，超出预览上限时会使用受限预览。显示旋转不会修改原文件。", "清览", MessageBoxButton.OK, MessageBoxImage.Information);
}

public sealed class UserSettings
{
    public bool Dark { get; set; }
    public double TileWidth { get; set; } = 210;
    public bool IncludeSubfolders { get; set; }
    public bool Square { get; set; }
    public bool ShowNames { get; set; }
    public int Sort { get; set; }
    public bool SortDescending { get; set; }
    public List<string> Folders { get; set; } = [];
    public static UserSettings Load()
    { try { return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(Path.Combine(AppPaths.Root, "settings.json"))) ?? new(); } catch { return new(); } }
    public void Save() { try { File.WriteAllText(Path.Combine(AppPaths.Root, "settings.json"), JsonSerializer.Serialize(this)); } catch { } }
}

public sealed class NaturalSort : IComparer<string>
{
    public static readonly NaturalSort Instance = new();
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int StrCmpLogicalW(string x, string y);
    public static int Compare(string x, string y) => StrCmpLogicalW(x, y);
    int IComparer<string>.Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
}


