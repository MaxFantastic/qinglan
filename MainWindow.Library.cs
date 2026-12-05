using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Qinglan;

public partial class MainWindow
{
    private readonly FavoriteStore _favorites = new();
    private bool _favoritesView, _isLoading, _fileOperationBusy;
    private string _scanNotes = "";
    private System.Windows.Media.Imaging.BitmapSource? _clipboardImage;
    private ArchiveSession? _archiveSession;
    private FileSystemWatcher? _folderWatcher;
    private string? _watchedFolder;
    private bool _watchedRecursive;
    private readonly DispatcherTimer _watcherDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private void InitializeLibraryFeatures()
    {
        RecursiveBox.IsChecked = _settings.IncludeSubfolders;
        if (_settings.IncludeSubfolders) FilterPanel.Visibility = Visibility.Visible;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        _watcherDebounceTimer.Tick += async (_, _) => { _watcherDebounceTimer.Stop(); await SyncWatchedFolderAsync(); };
        Closing += (_, e) => { if (_fileOperationBusy) { e.Cancel = true; ShowToast("正在完成文件操作，请稍候再关闭。"); } };
        if (_favorites.LoadWarning != null) Loaded += (_, _) => ShowToast(_favorites.LoadWarning);
        UpdateLibraryNavigation();
    }
    private PhotoItem? CurrentPhoto => Preview.Visibility == Visibility.Visible
        ? (_clipboardImage != null ? null : _visible.ElementAtOrDefault(_previewIndex))
        : _visible.ElementAtOrDefault(Wall.SelectedIndex);
    private void ShowToast(string message)
    { if (_closed) return; ToastText.Text = message; Toast.Visibility = Visibility.Visible; _toastTimer.Stop(); _toastTimer.Start(); }
    private void SetLoading(bool value)
    {
        _isLoading = value; StopScanButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        FooterHint.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        RecursiveBox.IsEnabled = !value && !_favoritesView;
        ThumbnailProgress.IsIndeterminate = value;
        ThumbnailProgress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
    private void UpdateLibraryNavigation()
    {
        if (FavoritesButton == null) return;
        FavoritesCount.Text = _favorites.Count.ToString("N0");
        bool archive = _archiveSession != null;
        PhotosButton.Background = (_favoritesView || archive) ? Brushes.Transparent : (Brush)Resources["SelectionBrush"];
        FavoritesButton.Background = _favoritesView ? (Brush)Resources["SelectionBrush"] : Brushes.Transparent;
        PhotosButton.Foreground = (Brush)Resources[(_favoritesView || archive) ? "InkBrush" : "BlueBrush"];
        FavoritesButton.Foreground = (Brush)Resources[_favoritesView ? "BlueBrush" : "InkBrush"];
        RecursiveBox.IsEnabled = !_favoritesView && !archive && !_isLoading;
        UpdateFilterCaption();
    }
    private void UpdateFavoriteButton(PhotoItem item)
    {
        bool saved = _archiveSession == null && _favorites.Contains(item.Path); item.IsFavorite = saved;
        FavoriteLabel.Text = saved ? "已收藏" : "收藏";
        FavoriteButton.Foreground = saved ? new SolidColorBrush(Color.FromRgb(255, 112, 139)) : Brushes.White;
        FavoriteGlyph.Fill = saved ? FavoriteButton.Foreground : Brushes.Transparent;
        FavoriteButton.IsEnabled = _archiveSession == null && !_fileOperationBusy && _favorites.LoadWarning == null;
    }
    private void UpdateStatus()
    {
        if (_isLoading) return;
        int failures = _visible.Count(p => p.Error != null);
        var visible = Wall.Layout.Query(Wall.Offset, Wall.Offset + Wall.ViewHeight).Where(e => e.Item.Error == null).ToArray();
        int ready = visible.Count(e => Wall.Images.Get(e.Item.Path) != null);
        bool loading = visible.Length > ready && Preview.Visibility != Visibility.Visible;
        StatusText.Text = $"{_visible.Count:N0} 张照片" + (_visible.Count != _all.Count ? $" / 共 {_all.Count:N0} 张" : "") + _scanNotes +
            (loading ? $" · 正在准备 {ready}/{visible.Length}" : "") + (failures > 0 ? $" · {failures} 张暂无法预览" : "");
        ThumbnailProgress.IsIndeterminate = false; ThumbnailProgress.Value = visible.Length == 0 ? 100 : ready * 100.0 / visible.Length;
        ThumbnailProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = failures > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private async Task LoadLibraryAsync(string? folder, bool favorites, bool preserve, string? selectedPath = null, string? includeFile = null)
    {
        if (_closed || _fileOperationBusy) return;
        bool reopen = preserve && Preview.Visibility == Visibility.Visible;
        selectedPath ??= preserve ? CurrentPhoto?.Path : null;
        int priorIndex = preserve ? (reopen ? _previewIndex : Wall.SelectedIndex) : -1;
        double offset = preserve ? (reopen ? _returnOffset : Scroller.VerticalOffset) : 0;
        BackToGallery(); _neighborCts.Cancel();
        StopFolderWatcher();
        _archiveSession?.Dispose(); _archiveSession = null;
        _folderCts.Cancel(); _folderCts = new(); _thumbCts.Cancel(); _thumbCts = new(); _pending.Clear();
        int version = ++_folderVersion; var token = _folderCts.Token;
        var favoritePaths = favorites ? _favorites.Snapshot() : [];
        bool recursive = RecursiveBox.IsChecked == true;
        SetLoading(true); StatusText.Text = favorites ? "正在读取收藏…" : recursive ? "正在扫描文件夹及子文件夹…" : "正在读取文件夹…";
        bool committed = false;
        try
        {
            var result = await Task.Run(() => favorites ? LibraryScanner.Favorites(favoritePaths, token) : LibraryScanner.Scan(folder!, recursive, token, includeFile), token);
            if (_closed || version != _folderVersion) return;
            bool sameCollection = preserve && favorites == _favoritesView && (favorites || string.Equals(_folder, Path.GetFullPath(folder!), StringComparison.OrdinalIgnoreCase));
            var old = _all.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
            if (!sameCollection) Wall.Images.Clear();
            foreach (var item in result.Items)
            {
                item.IsFavorite = _favorites.Contains(item.Path);
                if (sameCollection && old.TryGetValue(item.Path, out var previous))
                {
                    if (item.Length == previous.Length && item.Modified == previous.Modified)
                    { item.Width = previous.Width; item.Height = previous.Height; item.Error = previous.Error; }
                    else Wall.Images.Remove(item.Path);
                }
            }
            _favoritesView = favorites; _all = result.Items;
            if (!favorites)
            {
                _folder = Path.GetFullPath(folder!);
                _settings.Folders.RemoveAll(p => p.Equals(_folder, StringComparison.OrdinalIgnoreCase));
                _settings.Folders.Insert(0, _folder); _settings.Folders = _settings.Folders.Take(6).ToList();
                _settings.Save(); RefreshRecent();
            }
            Heading.Text = favorites ? "收藏" : new DirectoryInfo(_folder!).Name is { Length: > 0 } name ? name : "照片";
            _scanNotes = (favorites ? "" : recursive ? " · 包含子文件夹" : "") + (result.SkippedFolders > 0 ? $" · 跳过 {result.SkippedFolders} 个目录" : "") + (result.MissingFiles > 0 ? $" · {result.MissingFiles} 项暂时离线" : "");
            FolderText.Text = favorites ? $"{_all.Count:N0} 项 · 共 {_favorites.Count:N0} 个收藏记录" : $"{_all.Count:N0} 项 · {_folder}";
            FolderText.ToolTip = favorites ? "收藏不会复制原图；磁盘离线时保留收藏记录。" : _folder;
            Title = $"{Heading.Text} · 清览"; UpdateLibraryNavigation();
            ApplyFilter(selectedPath); Scroller.ScrollToVerticalOffset(offset); committed = true;
            int selected = selectedPath == null ? -1 : _visible.FindIndex(p => p.Path.Equals(selectedPath, StringComparison.OrdinalIgnoreCase));
            if (selected < 0 && priorIndex >= 0 && _visible.Count > 0) selected = Math.Min(priorIndex, _visible.Count - 1);
            Wall.Select(selected);
            if (!favorites && _folder != null) StartFolderWatcher(_folder, recursive);
        }
        catch (OperationCanceledException) { if (!_closed && version == _folderVersion) ShowToast("已停止扫描，保留原来的浏览内容。"); }
        catch (Exception ex)
        { if (!_closed && version == _folderVersion) MessageBox.Show(this, "读取没有完成。\n\n" + ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information); }
        finally
        {
            if (!_closed && version == _folderVersion)
            { SetLoading(false); UpdateLibraryNavigation(); UpdateStatus(); RequestThumbnails(); }
        }
        if (!_closed && committed && version == _folderVersion && reopen && Wall.SelectedIndex >= 0) await OpenPreviewAsync(Wall.SelectedIndex);
    }
    private async Task OpenArchiveAsync(string archivePath)
    {
        if (_closed || _fileOperationBusy) return;
        archivePath = Path.GetFullPath(archivePath);
        BackToGallery(); _neighborCts.Cancel();
        StopFolderWatcher();
        _archiveSession?.Dispose(); _archiveSession = null;
        _folderCts.Cancel(); _folderCts = new(); _thumbCts.Cancel(); _thumbCts = new(); _pending.Clear();
        int version = ++_folderVersion; var token = _folderCts.Token;
        SetLoading(true); StatusText.Text = "正在打开图包…";
        try
        {
            var session = await Task.Run(() => ArchiveLibrary.Open(archivePath, token), token);
            if (_closed || version != _folderVersion) { session.Dispose(); return; }
            _archiveSession = session;
            _favoritesView = false;
            Wall.Images.Clear();
            _all = session.Items;
            Heading.Text = Path.GetFileName(archivePath);
            _scanNotes = " · 图包预览" + (session.SkippedCount > 0 ? $" · 跳过 {session.SkippedCount} 项" : "");
            FolderText.Text = $"{_all.Count:N0} 项 · 图包 · {archivePath}";
            FolderText.ToolTip = archivePath;
            Title = $"{Heading.Text} · 清览";
            UpdateLibraryNavigation();
            ApplyFilter(resetScroll: true);
            if (_visible.Count > 0) Wall.Select(0);
            if (session.TruncatedByBudget) ShowToast($"图包较大，已按 512 MiB 预算载入前 {session.Items.Count} 张图片。");
        }
        catch (OperationCanceledException) { if (!_closed && version == _folderVersion) ShowToast("已停止打开图包"); }
        catch (Exception ex)
        { if (!_closed && version == _folderVersion) MessageBox.Show(this, "无法打开图包。\n\n" + ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information); }
        finally
        {
            if (!_closed && version == _folderVersion)
            { SetLoading(false); UpdateLibraryNavigation(); UpdateStatus(); RequestThumbnails(); }
        }
    }
    private void StartFolderWatcher(string folder, bool recursive)
    {
        StopFolderWatcher();
        try
        {
            if (!Directory.Exists(folder)) return;
            _watchedFolder = folder;
            _watchedRecursive = recursive;
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = recursive,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.DirectoryName,
                InternalBufferSize = 32 * 1024
            };
            watcher.Created += OnWatcherEvent;
            watcher.Deleted += OnWatcherEvent;
            watcher.Renamed += OnWatcherRenamed;
            watcher.Changed += OnWatcherEvent;
            watcher.EnableRaisingEvents = true;
            _folderWatcher = watcher;
        }
        catch { }
    }
    private void StopFolderWatcher()
    {
        _watcherDebounceTimer.Stop();
        _watchedFolder = null;
        if (_folderWatcher != null)
        {
            _folderWatcher.EnableRaisingEvents = false;
            _folderWatcher.Dispose();
            _folderWatcher = null;
        }
    }
    private void OnWatcherEvent(object sender, FileSystemEventArgs e) => ScheduleWatcherSync(e.FullPath);
    private void OnWatcherRenamed(object sender, RenamedEventArgs e) => ScheduleWatcherSync(e.FullPath);
    private void ScheduleWatcherSync(string? path)
    {
        if (_closed || _fileOperationBusy || _isLoading || _favoritesView || _archiveSession != null) return;
        if (!string.IsNullOrEmpty(path))
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith(".qinglan-", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || _fileOperationBusy || _isLoading || _favoritesView || _archiveSession != null) return;
            _watcherDebounceTimer.Stop();
            _watcherDebounceTimer.Start();
        });
    }
    private async Task SyncWatchedFolderAsync()
    {
        if (_closed || _fileOperationBusy || _isLoading || _favoritesView || _archiveSession != null || _watchedFolder == null) return;
        if (!Directory.Exists(_watchedFolder)) { await ReloadLibraryAsync(); return; }
        if (Preview.Visibility != Visibility.Visible)
        {
            await ReloadLibraryAsync();
            return;
        }
        if (_clipboardImage != null) return;
        string folder = _watchedFolder;
        bool recursive = _watchedRecursive;
        int version = _folderVersion;
        string? currentPath = CurrentPhoto?.Path;
        try
        {
            var result = await Task.Run(() => LibraryScanner.Scan(folder, recursive));
            if (_closed || version != _folderVersion || _favoritesView || _archiveSession != null || _fileOperationBusy) return;
            var old = _all.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
            bool currentModified = false;
            foreach (var item in result.Items)
            {
                item.IsFavorite = _favorites.Contains(item.Path);
                if (old.TryGetValue(item.Path, out var previous))
                {
                    if (item.Length == previous.Length && item.Modified == previous.Modified)
                    { item.Width = previous.Width; item.Height = previous.Height; item.Error = previous.Error; }
                    else
                    {
                        Wall.Images.Remove(item.Path);
                        _previews.Remove(item);
                        if (currentPath != null && item.Path.Equals(currentPath, StringComparison.OrdinalIgnoreCase))
                            currentModified = true;
                    }
                }
            }
            _all = result.Items;
            _visible = GalleryPresentation.Query(_all, SearchBox.Text, SortBox.SelectedIndex, _sortDescending, FormatBox.SelectedIndex);
            Wall.Items = _visible;
            FolderText.Text = $"{_all.Count:N0} 项 · {_folder}";
            Filmstrip.Items = _visible;
            if (currentPath == null) return;
            int idx = _visible.FindIndex(p => p.Path.Equals(currentPath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                if (_visible.Count == 0) { BackToGallery(); return; }
                int next = GalleryPresentation.NextIndexAfterRemoval(_previewIndex, _visible.Count);
                _previewIndex = -1;
                await OpenPreviewAsync(next, false);
                return;
            }
            _previewIndex = idx;
            PreviewCount.Text = $"{idx + 1} / {_visible.Count}";
            Filmstrip.SelectedIndex = idx;
            Wall.Select(idx);
            UpdateStatus();
            if (currentModified)
            {
                _previewIndex = -1;
                await OpenPreviewAsync(idx, false);
            }
        }
        catch { }
    }
    private Task ReloadLibraryAsync(string? selectedPath = null)
    {
        if (_fileOperationBusy || _archiveSession != null || (_folder == null && !_favoritesView)) return Task.CompletedTask;
        return LoadLibraryAsync(_folder, _favoritesView, true, selectedPath);
    }
    private async void Recursive_Changed(object sender, RoutedEventArgs e)
    {
        UpdateFilterCaption();
        if (!IsLoaded || _favoritesView || _fileOperationBusy) return;
        _settings.IncludeSubfolders = RecursiveBox.IsChecked == true; _settings.Save();
        if (_folder != null) await ReloadLibraryAsync();
    }
    private async void Favorites_Click(object sender, RoutedEventArgs e)
    {
        if (_fileOperationBusy) return;
        SearchBox.Clear(); await LoadLibraryAsync(_folder, true, false);
    }
    private void StopScan_Click(object sender, RoutedEventArgs e) => _folderCts.Cancel();
    private async Task ToggleFavoriteAsync(PhotoItem? item)
    {
        if (item == null || _fileOperationBusy || _isLoading) return;
        if (_archiveSession != null) { ShowToast("图包中的临时图片不支持收藏，可先复制到本地文件夹。"); return; }
        try
        {
            bool added = _favorites.Toggle(item.Path); item.IsFavorite = added;
            UpdateLibraryNavigation(); UpdateFavoriteButton(item); Wall.InvalidateVisual(); ShowToast(added ? "已收藏" : "已取消收藏");
            if (_favoritesView && !added) await RemovePhotoInPlaceAsync(item);
        }
        catch (Exception ex) { ShowToast("收藏未保存：" + ex.Message); }
    }
    private async void Favorite_Click(object sender, RoutedEventArgs e) => await ToggleFavoriteAsync(CurrentPhoto);
    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (_clipboardImage != null) OpenClipboardMenu((UIElement)sender);
        else if (CurrentPhoto is { } item) OpenPhotoMenu(item, (UIElement)sender, false);
    }
    private void Info_Click(object sender, RoutedEventArgs e) => ToggleInfoPanel();
    private void OpenClipboardMenu(UIElement target)
    {
        if (_clipboardImage == null) return;
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom, Background = (Brush)Resources["SurfaceBrush"], Foreground = (Brush)Resources["InkBrush"], FontFamily = FontFamily, FontSize = 13 };
        void Add(string name, string shortcut, Action action)
        {
            var entry = new MenuItem { Header = name, InputGestureText = shortcut, Background = menu.Background, Foreground = menu.Foreground };
            entry.Click += (_, _) => action(); menu.Items.Add(entry);
        }
        Add("保存图片…", "Ctrl+S", SaveClipboardImage);
        Add("复制图像画面", "Ctrl+C", () => _ = CopyPhotoImageAsync(null));
        Add("图片信息", "I", ToggleInfoPanel);
        menu.IsOpen = true;
    }
    private void OpenPhotoMenu(PhotoItem item, UIElement target, bool atMouse)
    {
        if (_isLoading || _fileOperationBusy) return;
        var menu = new ContextMenu { PlacementTarget = target, Placement = atMouse ? PlacementMode.MousePoint : PlacementMode.Bottom, Background = (Brush)Resources["SurfaceBrush"], Foreground = (Brush)Resources["InkBrush"], FontFamily = FontFamily, FontSize = 13 };
        void Add(string name, string shortcut, Action action)
        {
            var entry = new MenuItem { Header = name, InputGestureText = shortcut, Background = menu.Background, Foreground = menu.Foreground };
            entry.Click += (_, _) => action(); menu.Items.Add(entry);
        }
        void AddToggle(string name, bool isChecked, Action action)
        {
            var entry = new MenuItem { Header = name, IsCheckable = true, IsChecked = isChecked, Background = menu.Background, Foreground = menu.Foreground };
            entry.Click += (_, _) => action(); menu.Items.Add(entry);
        }

        var batch = Preview.Visibility != Visibility.Visible && Wall.SelectionCount > 1 ? SelectedPhotos() : [];
        if (batch.Length > 1)
        {
            Add($"打开当前照片（已选 {batch.Length} 张）", "Enter", () => _ = OpenPreviewAsync(_visible.IndexOf(item), true));
            if (_archiveSession == null) Add($"批量收藏 / 取消收藏（{batch.Length} 张）", "", () => _ = BatchFavoriteAsync(batch));
            menu.Items.Add(new Separator());
            Add($"复制到文件夹（{batch.Length} 张）…", "", () => _ = BatchTransferAsync(batch, false));
            if (_archiveSession == null) Add($"移动到文件夹（{batch.Length} 张）…", "", () => _ = BatchTransferAsync(batch, true));
            Add($"复制图片文件（{batch.Length} 张）", "Ctrl+C", () => CopyPhotos(batch));
            if (_archiveSession == null)
            {
                menu.Items.Add(new Separator());
                Add($"移到回收站（{batch.Length} 张）…", "Delete", () => _ = BatchRecycleAsync(batch));
            }
            menu.Items.Add(new Separator());
            Add("取消多选", "Esc", () => Wall.ClearMultiSelection());
            menu.IsOpen = true;
            return;
        }

        Add("查看大图", "Enter", () => _ = OpenPreviewAsync(_visible.IndexOf(item), true));
        if (_archiveSession == null) Add(_favorites.Contains(item.Path) ? "取消收藏" : "收藏图片", "F", () => _ = ToggleFavoriteAsync(item));
        menu.Items.Add(new Separator());
        if (_archiveSession == null) Add("重命名…", "F2", () => _ = RenamePhotoAsync(item));
        Add("另存为 / 转换格式…", "Ctrl+Shift+S", () => _ = ExportPhotoAsync(item));
        Add("复制到文件夹…", "", () => _ = TransferPhotoAsync(item, false));
        if (_archiveSession == null) Add("移动到文件夹…", "", () => _ = TransferPhotoAsync(item, true));
        Add("复制图片文件", "Ctrl+C", () => CopyPhoto(item, false));
        Add("复制图像画面", "Ctrl+Alt+C", () => _ = CopyPhotoImageAsync(item));
        if (_archiveSession == null) Add("复制完整路径", "Ctrl+Shift+C", () => CopyPhoto(item, true));
        Add(_archiveSession != null ? "在资源管理器中显示图包" : "在资源管理器中显示", "", () =>
        {
            try { ShellFiles.Reveal(_archiveSession?.ArchivePath ?? item.Path); } catch (Exception ex) { ShowToast(ex.Message); }
        });
        Add("图片信息", "Alt+Enter", () => ShowPhotoInfo(item));
        if (Preview.Visibility == Visibility.Visible)
        {
            menu.Items.Add(new Separator());
            AddToggle("显示底部缩略图条 (G)", _showFilmstrip, ToggleFilmstrip);
            AddToggle("窗口置顶 (T)", Topmost, ToggleTopmost);
            AddToggle("滚轮切图（按住 Ctrl 缩放）", ZoomView.WheelNavigates, ToggleWheelMode);
            AddToggle("单窗口复用（双击图片在当前窗口打开）", _settings.SingleInstance, ToggleSingleInstance);
        }
        if (_archiveSession == null)
        {
            menu.Items.Add(new Separator());
            Add("移到回收站…", "Delete", () => _ = RecyclePhotoAsync(item));
        }
        menu.IsOpen = true;
    }
    private PhotoItem[] SelectedPhotos() =>
        Wall.SelectedIndices.OrderBy(i => i).Where(i => i >= 0 && i < _visible.Count).Select(i => _visible[i]).ToArray();
    private void UpdateBatchBar()
    {
        if (BatchBar == null) return;
        int count = Preview.Visibility != Visibility.Visible ? Wall.SelectionCount : 0;
        if (count <= 1) { BatchBar.Visibility = Visibility.Collapsed; return; }
        BatchCountText.Text = $"已选 {count} 张";
        bool allowMutate = _archiveSession == null;
        BatchFavoriteButton.Visibility = allowMutate ? Visibility.Visible : Visibility.Collapsed;
        BatchMoveButton.Visibility = allowMutate ? Visibility.Visible : Visibility.Collapsed;
        BatchRecycleButton.Visibility = allowMutate ? Visibility.Visible : Visibility.Collapsed;
        BatchBar.Visibility = Visibility.Visible;
    }
    private void BatchClear_Click(object sender, RoutedEventArgs e) => Wall.ClearMultiSelection();
    private async void BatchFavorite_Click(object sender, RoutedEventArgs e) => await BatchFavoriteAsync(SelectedPhotos());
    private async void BatchCopy_Click(object sender, RoutedEventArgs e) => await BatchTransferAsync(SelectedPhotos(), false);
    private async void BatchMove_Click(object sender, RoutedEventArgs e) => await BatchTransferAsync(SelectedPhotos(), true);
    private async void BatchRecycle_Click(object sender, RoutedEventArgs e) => await BatchRecycleAsync(SelectedPhotos());
    private async Task BatchFavoriteAsync(PhotoItem[] items)
    {
        if (items.Length == 0 || _archiveSession != null || _fileOperationBusy || _isLoading) return;
        try
        {
            bool add = items.Any(p => !_favorites.Contains(p.Path));
            int changed = 0;
            foreach (var item in items)
            {
                if (add && !_favorites.Contains(item.Path)) { _favorites.Toggle(item.Path); item.IsFavorite = true; changed++; }
                else if (!add && _favorites.Contains(item.Path)) { _favorites.Toggle(item.Path); item.IsFavorite = false; changed++; }
            }
            UpdateLibraryNavigation(); Wall.InvalidateVisual();
            ShowToast(add ? $"已收藏 {changed} 张图片" : $"已取消收藏 {changed} 张图片");
            if (_favoritesView && !add) await ReloadLibraryAsync();
        }
        catch (Exception ex) { ShowToast("批量收藏未完成：" + ex.Message); }
    }
    private async Task BatchTransferAsync(PhotoItem[] items, bool move)
    {
        if (items.Length == 0 || _fileOperationBusy || _isLoading) return;
        if (move && _archiveSession != null) { ShowToast("图包文件不支持移动，请使用复制到文件夹。"); return; }
        var dialog = new OpenFolderDialog { Title = move ? $"将 {items.Length} 张图片移动到…" : $"将 {items.Length} 张图片复制到…", InitialDirectory = _folder ?? Path.GetDirectoryName(items[0].Path)!, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        _fileOperationBusy = true; _detailCts.Cancel(); _neighborCts.Cancel(); _thumbCts.Cancel();
        ShowToast(move ? $"正在移动 {items.Length} 张图片…" : $"正在复制 {items.Length} 张图片…");
        int succeeded = 0, skipped = 0;
        try
        {
            foreach (var item in items)
            {
                try
                {
                    string target = await PhotoFiles.TransferAsync(item.Path, dialog.FolderName, move);
                    if (move) { try { _favorites.Relocate(item.Path, target); } catch { } }
                    succeeded++;
                }
                catch { skipped++; }
            }
            ShowToast(skipped > 0 ? $"已完成 {succeeded} 张，跳过 {skipped} 张（同名或不可访问）" : (move ? $"已移动 {succeeded} 张图片" : $"已复制 {succeeded} 张图片"));
        }
        finally { _fileOperationBusy = false; UpdateLibraryNavigation(); }
        if (move && succeeded > 0) await ReloadLibraryAsync();
    }
    private async Task BatchRecycleAsync(PhotoItem[] items)
    {
        if (items.Length == 0 || _archiveSession != null || _fileOperationBusy || _isLoading) return;
        if (MessageBox.Show(this, $"将选中的 {items.Length} 张图片移到 Windows 回收站？\n\n成功后可在回收站中恢复。", "批量移到回收站", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var owner = new WindowInteropHelper(this).Handle;
        _fileOperationBusy = true; _detailCts.Cancel(); _neighborCts.Cancel(); _thumbCts.Cancel();
        ShowToast($"正在将 {items.Length} 张图片移到回收站…");
        int succeeded = 0, skipped = 0;
        try
        {
            foreach (var item in items)
            {
                try
                {
                    PhotoFiles.RequireRecyclableFile(item.Path);
                    await ShellFiles.RecycleAsync(item.Path, owner);
                    try { _favorites.Remove(item.Path); } catch { }
                    succeeded++;
                }
                catch { skipped++; }
            }
            ShowToast(skipped > 0 ? $"已移到回收站 {succeeded} 张，跳过 {skipped} 张" : $"已将 {succeeded} 张图片移到回收站");
        }
        finally { _fileOperationBusy = false; UpdateLibraryNavigation(); }
        if (succeeded > 0) await ReloadLibraryAsync();
    }
    private void CopyPhotos(IReadOnlyList<PhotoItem> items)
    {
        if (items.Count == 0) return;
        try
        {
            var paths = new StringCollection();
            foreach (var item in items) paths.Add(item.Path);
            Clipboard.SetFileDropList(paths);
            ShowToast($"已复制 {items.Count} 个图片文件，可粘贴到资源管理器。");
        }
        catch (ExternalException) { ShowToast("剪贴板正在使用，请稍后重试。"); }
    }
    private async Task ExportCurrentPhotoAsync()
    {
        if (_clipboardImage != null && Preview.Visibility == Visibility.Visible) { SaveClipboardImage(); return; }
        if (CurrentPhoto is { } item) await ExportPhotoAsync(item);
    }
    private async Task ExportPhotoAsync(PhotoItem item)
    {
        if (_fileOperationBusy || _isLoading) return;
        string stem = Path.GetFileNameWithoutExtension(item.Name);
        var dialog = new SaveFileDialog
        {
            Title = "另存为 / 转换格式",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg|WebP 图片 (*.webp)|*.webp|BMP 位图 (*.bmp)|*.bmp",
            DefaultExt = ".png",
            FileName = stem + ".png"
        };
        if (_folder != null && Directory.Exists(_folder)) dialog.InitialDirectory = _folder;
        if (dialog.ShowDialog(this) != true) return;
        int rotation = Preview.Visibility == Visibility.Visible && CurrentPhoto?.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase) == true
            ? ZoomView.Rotation
            : 0;
        ShowToast("正在导出图片…");
        try
        {
            await ImageExporter.ExportAsync(item.Path, dialog.FileName, rotation, 90);
            ShowToast("已导出：" + Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导出没有完成。\n\n" + ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
    private void CopyPhoto(PhotoItem item, bool pathOnly)
    {
        try
        {
            if (pathOnly) Clipboard.SetText(item.Path);
            else { var paths = new StringCollection { item.Path }; Clipboard.SetFileDropList(paths); }
            ShowToast(pathOnly ? "已复制完整路径" : "已复制图片文件，可粘贴到资源管理器。");
        }
        catch (ExternalException) { ShowToast("剪贴板正在使用，请稍后重试。"); }
    }
    private void ShowPhotoInfo(PhotoItem item)
    {
        var dialog = new Window { Owner = this, Title = "图片信息", Width = 540, Height = 450, MinWidth = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)Resources["SurfaceBrush"], Foreground = (Brush)Resources["InkBrush"], FontFamily = FontFamily, FontSize = 13 };
        WindowChromeHelper.AttachDarkTitleBar(dialog, () => _dark);
        var exif = PhotoMetadataReader.Read(item.Path);
        var lines = new List<string>
        {
            item.Name,
            "",
            "位置",
            item.Path,
            "",
            $"尺寸：{(item.Width > 0 ? $"{item.Width:N0} × {item.Height:N0} 像素" : "尚未读取")}",
            $"格式：{item.Extension}",
            $"大小：{PhotoFiles.SizeText(item.Length)}（{item.Length:N0} 字节）",
            $"修改时间：{item.Modified.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            $"收藏：{(_favorites.Contains(item.Path) ? "已收藏" : "未收藏")}"
        };
        if (exif.HasAny)
        {
            lines.Add("");
            if (exif.DateTaken != null) lines.Add($"拍摄时间：{exif.DateTaken}");
            if (exif.Camera != null) lines.Add($"相机：{exif.Camera}");
            if (exif.Lens != null) lines.Add($"镜头：{exif.Lens}");
            if (exif.Exposure != null) lines.Add($"拍摄参数：{exif.Exposure}");
            if (exif.ColorProfile != null) lines.Add($"色彩配置：{exif.ColorProfile}");
            if (exif.Gps != null) lines.Add($"拍摄位置：{exif.Gps}");
        }
        dialog.Content = new TextBox { Text = string.Join("\n", lines), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = dialog.Background, Foreground = dialog.Foreground, BorderThickness = new Thickness(0), Margin = new Thickness(24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { dialog.Close(); e.Handled = true; } };
        dialog.ShowDialog();
    }
    private async Task RenamePhotoAsync(PhotoItem item)
    {
        if (_fileOperationBusy || _isLoading) return;
        if (_archiveSession != null) { ShowToast("图包中的图片不支持原地重命名。"); return; }
        var dialog = new RenameDialog(this, item); if (dialog.ShowDialog() != true) return;
        var result = await MutatePhotoAsync(item, "正在重命名…", async () => await Task.Run(() => PhotoFiles.Rename(item.Path, dialog.Stem)), true, "已重命名", reloadOnSuccess: false);
        if (result.Changed && result.Target != null) await ReplacePhotoInPlaceAsync(item, result.Target);
    }
    private async Task TransferPhotoAsync(PhotoItem item, bool move)
    {
        if (_fileOperationBusy || _isLoading) return;
        if (move && _archiveSession != null) { ShowToast("图包文件不支持移动，请使用复制到文件夹。"); return; }
        var dialog = new OpenFolderDialog { Title = move ? "选择移动到的文件夹" : "选择复制到的文件夹", InitialDirectory = Path.GetDirectoryName(item.Path)!, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        bool inScope = IsFolderInCurrentView(dialog.FolderName);
        var result = await MutatePhotoAsync(item, move ? "正在移动图片…" : "正在复制图片…", async () => await PhotoFiles.TransferAsync(item.Path, dialog.FolderName, move), move, move ? "已移动图片" : "已复制图片", reloadOnSuccess: inScope);
        if (result.Changed && move && !inScope) await RemovePhotoInPlaceAsync(item);
    }
    private async Task RecyclePhotoAsync(PhotoItem item)
    {
        if (_fileOperationBusy || _isLoading) return;
        if (_archiveSession != null) { ShowToast("图包中的临时图片不支持移到回收站。"); return; }
        try { PhotoFiles.RequireRecyclableFile(item.Path); } catch (Exception ex) { ShowToast(ex.Message); return; }
        if (MessageBox.Show(this, $"将这张图片移到 Windows 回收站？\n\n{item.Name}\n{item.Path}\n\n成功后可在回收站中恢复。", "移到回收站", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var owner = new WindowInteropHelper(this).Handle;
        var result = await MutatePhotoAsync(item, "正在移到回收站…", async () =>
        {
            await ShellFiles.RecycleAsync(item.Path, owner); return null;
        }, true, "已移到回收站，可在 Windows 回收站中恢复", reloadOnSuccess: false);
        if (result.Changed) await RemovePhotoInPlaceAsync(item);
    }
    private bool IsFolderInCurrentView(string destinationFolder)
    {
        if (_favoritesView) return true;
        if (_folder == null) return false;
        string root = Path.GetFullPath(_folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string dest = Path.GetFullPath(destinationFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (root.Equals(dest, StringComparison.OrdinalIgnoreCase)) return true;
        return RecursiveBox.IsChecked == true && dest.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
    private async Task RemovePhotoInPlaceAsync(PhotoItem item)
    {
        int oldVisibleIndex = _visible.FindIndex(p => p.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
        _all.RemoveAll(p => p.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
        _visible.RemoveAll(p => p.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
        Wall.Images.Remove(item.Path);
        _previews.Remove(item);
        Wall.Items = _visible;

        FolderText.Text = _favoritesView
            ? $"{_all.Count:N0} 项 · 共 {_favorites.Count:N0} 个收藏记录"
            : $"{_all.Count:N0} 项 · {_folder}";
        EmptyState.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = _all.Count == 0 ? (_favoritesView ? "还没有可显示的收藏" : "这个文件夹里还没有图片") : "没有匹配的图片";
        EmptyDescription.Text = _all.Count == 0 ? (_favoritesView ? "把喜欢的照片收藏在一起。暂时离线的记录会保留。" : "打开其他文件夹，或在筛选中包含子文件夹。") : "试试其他名称，或清除格式与搜索筛选。";
        EmptyOpenButton.Visibility = _all.Count == 0 && !_favoritesView ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();

        if (Preview.Visibility == Visibility.Visible && _clipboardImage == null)
        {
            if (_visible.Count == 0) { BackToGallery(); return; }
            int next = GalleryPresentation.NextIndexAfterRemoval(oldVisibleIndex >= 0 ? oldVisibleIndex : _previewIndex, _visible.Count);
            _previewIndex = -1;
            await OpenPreviewAsync(next, fromGallery: false);
            return;
        }

        int selected = GalleryPresentation.NextIndexAfterRemoval(oldVisibleIndex, _visible.Count);
        Reflow();
        Wall.Select(selected);
        RequestThumbnails();
    }
    private Task ReplacePhotoInPlaceAsync(PhotoItem oldItem, string newPath)
    {
        var updated = PhotoItem.FromFile(newPath);
        updated.Width = oldItem.Width;
        updated.Height = oldItem.Height;
        updated.Error = oldItem.Error;
        updated.IsFavorite = _favorites.Contains(newPath);
        updated.DisplayPath = _favoritesView || _folder == null ? newPath : Path.GetRelativePath(_folder, newPath);

        if (Wall.Images.Get(oldItem.Path) is { } thumb)
        {
            Wall.Images.Remove(oldItem.Path);
            Wall.Images.Put(newPath, thumb);
        }
        _previews.Remove(oldItem);

        int allIndex = _all.FindIndex(p => p.Path.Equals(oldItem.Path, StringComparison.OrdinalIgnoreCase));
        if (allIndex >= 0) _all[allIndex] = updated;
        else _all.Add(updated);

        _visible = GalleryPresentation.Query(_all, SearchBox.Text, SortBox.SelectedIndex, _sortDescending, FormatBox.SelectedIndex);
        Wall.Items = _visible;
        int newIndex = _visible.FindIndex(p => p.Path.Equals(newPath, StringComparison.OrdinalIgnoreCase));

        if (Preview.Visibility == Visibility.Visible && _clipboardImage == null)
        {
            if (newIndex < 0) { BackToGallery(); return Task.CompletedTask; }
            _previewIndex = newIndex;
            PreviewName.Text = updated.Name;
            PreviewName.ToolTip = updated.Path;
            PreviewCount.Text = $"{newIndex + 1} / {_visible.Count}";
            UpdateFavoriteButton(updated);
            UpdateInfoPanel(updated);
            Wall.Select(newIndex);
            ScheduleNeighbors(newIndex, _previewVersion);
            UpdateStatus();
            return Task.CompletedTask;
        }

        Reflow();
        Wall.Select(newIndex);
        RequestThumbnails();
        UpdateStatus();
        return Task.CompletedTask;
    }
    private async Task<(bool Changed, string? Target)> MutatePhotoAsync(PhotoItem item, string pending, Func<Task<string?>> operation, bool relocateFavorite, string done, bool reloadOnSuccess = true)
    {
        if (_fileOperationBusy || _isLoading) return (false, null);
        _fileOperationBusy = true; _detailCts.Cancel(); _neighborCts.Cancel(); _thumbCts.Cancel();
        ShowToast(pending); string? selected = item.Path; bool changed = false;
        try
        {
            var target = await operation(); changed = true; selected = target;
            if (relocateFavorite)
            {
                try { if (target == null) _favorites.Remove(item.Path); else _favorites.Relocate(item.Path, target); }
                catch (Exception ex) { MessageBox.Show(this, "文件操作已完成，但收藏路径未保存。\n\n" + ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information); }
            }
            ShowToast(done);
        }
        catch (OperationCanceledException) { ShowToast("已取消文件操作"); }
        catch (Exception ex) { MessageBox.Show(this, "文件操作没有完成。\n\n" + ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information); }
        finally { _fileOperationBusy = false; UpdateLibraryNavigation(); }
        if (changed && reloadOnSuccess) await ReloadLibraryAsync(selected);
        else if (!changed && !File.Exists(item.Path)) await RemovePhotoInPlaceAsync(item);
        else if (!changed) { RequestThumbnails(); if (Preview.Visibility == Visibility.Visible) UpdateFavoriteButton(item); }
        return (changed, selected);
    }
    private async Task CopyPhotoImageAsync(PhotoItem? item)
    {
        if (_closed) return;
        try
        {
            System.Windows.Media.Imaging.BitmapSource? source = null;
            int rotation = 0;
            if (_clipboardImage != null && Preview.Visibility == Visibility.Visible)
            {
                source = ZoomView.CurrentImage ?? _clipboardImage;
                rotation = ZoomView.Rotation;
            }
            else if (item != null)
            {
                if (Preview.Visibility == Visibility.Visible && CurrentPhoto?.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase) == true && ZoomView.CurrentImage != null)
                {
                    source = ZoomView.CurrentImage;
                    rotation = ZoomView.Rotation;
                }
                else
                {
                    ShowToast("正在准备图像画面…");
                    var frame = await _previews.LoadAsync(item, CancellationToken.None, 2560);
                    source = frame.Bitmap;
                }
            }
            if (source == null) { ShowToast("当前没有可复制的图像画面。"); return; }

            if (rotation % 360 != 0)
            {
                var rotated = new System.Windows.Media.Imaging.TransformedBitmap(source, new RotateTransform(rotation));
                rotated.Freeze();
                source = rotated;
            }

            var bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new System.Windows.Media.Imaging.FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            if (!bgra.IsFrozen) bgra.Freeze();

            using var pngStream = new MemoryStream();
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bgra));
            encoder.Save(pngStream);
            pngStream.Position = 0;

            var data = new DataObject();
            data.SetImage(bgra);
            data.SetData("PNG", pngStream, false);
            Clipboard.SetDataObject(data, true);
            ShowToast("已复制图像画面，可直接粘贴到聊天或文档。");
        }
        catch (ExternalException) { ShowToast("剪贴板正在使用，请稍后重试。"); }
        catch (Exception ex) { ShowToast("无法复制图像画面：" + ex.Message); }
    }
    private async Task PasteFromClipboardAsync()
    {
        if (_closed || _fileOperationBusy || _isLoading) return;
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                foreach (string? entry in files)
                {
                    if (!string.IsNullOrWhiteSpace(entry) && (File.Exists(entry) || Directory.Exists(entry)))
                    {
                        await OpenPathAsync(entry);
                        return;
                    }
                }
            }

            System.Windows.Media.Imaging.BitmapSource? bitmap = ReadClipboardBitmap();
            if (bitmap != null)
            {
                OpenClipboardPreview(bitmap);
                return;
            }

            if (Clipboard.ContainsText())
            {
                string candidate = Clipboard.GetText().Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(candidate) && (File.Exists(candidate) || Directory.Exists(candidate)))
                {
                    await OpenPathAsync(candidate);
                    return;
                }
            }

            ShowToast("剪贴板中没有可查看的图片或路径。");
        }
        catch (ExternalException) { ShowToast("剪贴板正在使用，请稍后重试。"); }
        catch (Exception ex) { ShowToast("无法读取剪贴板：" + ex.Message); }
    }
    private static System.Windows.Media.Imaging.BitmapSource? ReadClipboardBitmap()
    {
        if (Clipboard.GetData("PNG") is Stream pngStream)
        {
            try
            {
                pngStream.Position = 0;
                var frame = System.Windows.Media.Imaging.BitmapFrame.Create(pngStream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                converted.Freeze();
                return converted;
            }
            catch { }
        }
        if (Clipboard.ContainsImage())
        {
            var image = Clipboard.GetImage();
            if (image != null)
            {
                var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
                converted.Freeze();
                return converted;
            }
        }
        return null;
    }
    private void OpenClipboardPreview(System.Windows.Media.Imaging.BitmapSource bitmap)
    {
        StopAnimation();
        _detailTimer.Stop(); _detailCts.Cancel(); _neighborCts.Cancel(); _previewCts.Cancel(); _exifCts.Cancel();
        _thumbCts.Cancel();
        ++_previewVersion;
        _clipboardImage = bitmap;
        Preview.Visibility = Visibility.Visible;
        PreviewName.Text = "剪贴板图片";
        PreviewName.ToolTip = "来自系统剪贴板的临时图像（Ctrl+S 可保存为 PNG）";
        PreviewDetail.Text = $"{bitmap.PixelWidth:N0} × {bitmap.PixelHeight:N0}  ·  剪贴板";
        PreviewCount.Text = "剪贴板";
        PreviewNotice.Text = "";
        PreviewLoadingHint.Visibility = Visibility.Collapsed;
        FavoriteLabel.Text = "收藏";
        FavoriteButton.Foreground = Brushes.White;
        FavoriteGlyph.Fill = Brushes.Transparent;
        FavoriteButton.IsEnabled = false;
        UpdateClipboardInfoPanel(bitmap);
        SyncFullScreenPreviewChrome();
        Preview.UpdateLayout();
        bool hasAlpha = PreviewService.DetectTransparency(bitmap);
        ZoomView.SetImage(bitmap, bitmap.PixelWidth, bitmap.PixelHeight, hasAlpha);
        ZoomView.Focus();
        ShowToast("已打开剪贴板图片，Ctrl+S 可保存。");
    }
    private void SaveClipboardImage()
    {
        if (_clipboardImage == null) return;
        var source = ZoomView.CurrentImage ?? _clipboardImage;
        if (ZoomView.Rotation % 360 != 0)
        {
            var rotated = new System.Windows.Media.Imaging.TransformedBitmap(source, new RotateTransform(ZoomView.Rotation));
            rotated.Freeze();
            source = rotated;
        }
        var dialog = new SaveFileDialog
        {
            Title = "保存剪贴板图片",
            Filter = "PNG 图片|*.png",
            DefaultExt = ".png",
            FileName = $"剪贴板图片-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        if (_folder != null && Directory.Exists(_folder)) dialog.InitialDirectory = _folder;
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var stream = File.Create(dialog.FileName);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            encoder.Save(stream);
            ShowToast("已保存图片：" + Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex) { ShowToast("保存失败：" + ex.Message); }
    }
    private async Task<bool> HandleLibraryShortcutAsync(KeyEventArgs e)
    {
        if (IsPresentationInput(e.OriginalSource as DependencyObject) || _fileOperationBusy || _isLoading) return false;
        if (Preview.Visibility == Visibility.Visible && _clipboardImage != null)
        {
            if (e.Key == Key.C && (Keyboard.Modifiers == ModifierKeys.Control || Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt)))
            { await CopyPhotoImageAsync(null); return true; }
            if (e.Key == Key.I && Keyboard.Modifiers == ModifierKeys.None)
            { ToggleInfoPanel(); return true; }
            if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
            { OpenClipboardMenu(ZoomView); return true; }
            return false;
        }
        bool viewing = Preview.Visibility == Visibility.Visible || Wall.IsKeyboardFocusWithin;
        if (!viewing || CurrentPhoto is not { } item) return false;
        if (Preview.Visibility != Visibility.Visible && Wall.SelectionCount > 1)
        {
            var batch = SelectedPhotos();
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None) { await BatchFavoriteAsync(batch); return true; }
            if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None) { await BatchRecycleAsync(batch); return true; }
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyPhotos(batch); return true; }
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None) { await ToggleFavoriteAsync(item); return true; }
        if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None) { await RenamePhotoAsync(item); return true; }
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None) { await RecyclePhotoAsync(item); return true; }
        if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt)) { await CopyPhotoImageAsync(item); return true; }
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyPhoto(item, false); return true; }
        if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { CopyPhoto(item, true); return true; }
        if ((e.Key == Key.System && e.SystemKey == Key.Return && Keyboard.Modifiers == ModifierKeys.Alt)) { if (Preview.Visibility == Visibility.Visible) ToggleInfoPanel(); else ShowPhotoInfo(item); return true; }
        if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { OpenPhotoMenu(item, Preview.Visibility == Visibility.Visible ? ZoomView : Wall, false); return true; }
        return false;
    }
}
