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
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private void InitializeLibraryFeatures()
    {
        RecursiveBox.IsChecked = _settings.IncludeSubfolders;
        if (_settings.IncludeSubfolders) FilterPanel.Visibility = Visibility.Visible;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        Closing += (_, e) => { if (_fileOperationBusy) { e.Cancel = true; ShowToast("正在完成文件操作，请稍候再关闭。"); } };
        if (_favorites.LoadWarning != null) Loaded += (_, _) => ShowToast(_favorites.LoadWarning);
        UpdateLibraryNavigation();
    }
    private PhotoItem? CurrentPhoto => Preview.Visibility == Visibility.Visible
        ? _visible.ElementAtOrDefault(_previewIndex) : _visible.ElementAtOrDefault(Wall.SelectedIndex);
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
        PhotosButton.Background = _favoritesView ? Brushes.Transparent : (Brush)Resources["SelectionBrush"];
        FavoritesButton.Background = _favoritesView ? (Brush)Resources["SelectionBrush"] : Brushes.Transparent;
        PhotosButton.Foreground = (Brush)Resources[_favoritesView ? "InkBrush" : "BlueBrush"];
        FavoritesButton.Foreground = (Brush)Resources[_favoritesView ? "BlueBrush" : "InkBrush"];
        RecursiveBox.IsEnabled = !_favoritesView && !_isLoading;
        UpdateFilterCaption();
    }
    private void UpdateFavoriteButton(PhotoItem item)
    {
        bool saved = _favorites.Contains(item.Path); item.IsFavorite = saved;
        FavoriteLabel.Text = saved ? "已收藏" : "收藏";
        FavoriteButton.Foreground = saved ? new SolidColorBrush(Color.FromRgb(255, 112, 139)) : Brushes.White;
        FavoriteGlyph.Fill = saved ? FavoriteButton.Foreground : Brushes.Transparent;
        FavoriteButton.IsEnabled = !_fileOperationBusy && _favorites.LoadWarning == null;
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
    private Task ReloadLibraryAsync(string? selectedPath = null)
    {
        if (_fileOperationBusy || (_folder == null && !_favoritesView)) return Task.CompletedTask;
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
        try
        {
            bool added = _favorites.Toggle(item.Path); item.IsFavorite = added;
            UpdateLibraryNavigation(); UpdateFavoriteButton(item); Wall.InvalidateVisual(); ShowToast(added ? "已收藏" : "已取消收藏");
            if (_favoritesView && !added) await ReloadLibraryAsync();
        }
        catch (Exception ex) { ShowToast("收藏未保存：" + ex.Message); }
    }
    private async void Favorite_Click(object sender, RoutedEventArgs e) => await ToggleFavoriteAsync(CurrentPhoto);
    private void More_Click(object sender, RoutedEventArgs e) { if (CurrentPhoto is { } item) OpenPhotoMenu(item, (UIElement)sender, false); }
    private void Info_Click(object sender, RoutedEventArgs e) => ToggleInfoPanel();
    private void OpenPhotoMenu(PhotoItem item, UIElement target, bool atMouse)
    {
        if (_isLoading || _fileOperationBusy) return;
        var menu = new ContextMenu { PlacementTarget = target, Placement = atMouse ? PlacementMode.MousePoint : PlacementMode.Bottom, Background = (Brush)Resources["SurfaceBrush"], Foreground = (Brush)Resources["InkBrush"], FontFamily = FontFamily, FontSize = 13 };
        void Add(string name, string shortcut, Action action)
        {
            var entry = new MenuItem { Header = name, InputGestureText = shortcut, Background = menu.Background, Foreground = menu.Foreground };
            entry.Click += (_, _) => action(); menu.Items.Add(entry);
        }
        Add("查看大图", "Enter", () => _ = OpenPreviewAsync(_visible.IndexOf(item), true));
        Add(_favorites.Contains(item.Path) ? "取消收藏" : "收藏图片", "F", () => _ = ToggleFavoriteAsync(item));
        menu.Items.Add(new Separator());
        Add("重命名…", "F2", () => _ = RenamePhotoAsync(item));
        Add("复制到文件夹…", "", () => _ = TransferPhotoAsync(item, false));
        Add("移动到文件夹…", "", () => _ = TransferPhotoAsync(item, true));
        Add("复制图片文件", "Ctrl+C", () => CopyPhoto(item, false));
        Add("复制完整路径", "Ctrl+Shift+C", () => CopyPhoto(item, true));
        Add("在资源管理器中显示", "", () => { try { ShellFiles.Reveal(item.Path); } catch (Exception ex) { ShowToast(ex.Message); } });
        Add("图片信息", "Alt+Enter", () => ShowPhotoInfo(item));
        menu.Items.Add(new Separator());
        Add("移到回收站…", "Delete", () => _ = RecyclePhotoAsync(item));
        menu.IsOpen = true;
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
        var dialog = new Window { Owner = this, Title = "图片信息", Width = 530, Height = 400, MinWidth = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (Brush)Resources["SurfaceBrush"], Foreground = (Brush)Resources["InkBrush"], FontFamily = FontFamily, FontSize = 13 };
        string text = $"{item.Name}\n\n位置\n{item.Path}\n\n尺寸：{(item.Width > 0 ? $"{item.Width:N0} × {item.Height:N0} 像素" : "尚未读取")}\n格式：{item.Extension}\n大小：{PhotoFiles.SizeText(item.Length)}（{item.Length:N0} 字节）\n修改时间：{item.Modified.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n收藏：{(_favorites.Contains(item.Path) ? "已收藏" : "未收藏")}";
        dialog.Content = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = dialog.Background, Foreground = dialog.Foreground, BorderThickness = new Thickness(0), Margin = new Thickness(24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { dialog.Close(); e.Handled = true; } };
        dialog.ShowDialog();
    }
    private async Task RenamePhotoAsync(PhotoItem item)
    {
        if (_fileOperationBusy || _isLoading) return;
        var dialog = new RenameDialog(this, item); if (dialog.ShowDialog() != true) return;
        await MutatePhotoAsync(item, "正在重命名…", async () => await Task.Run(() => PhotoFiles.Rename(item.Path, dialog.Stem)), true, "已重命名");
    }
    private async Task TransferPhotoAsync(PhotoItem item, bool move)
    {
        if (_fileOperationBusy || _isLoading) return;
        var dialog = new OpenFolderDialog { Title = move ? "选择移动到的文件夹" : "选择复制到的文件夹", InitialDirectory = Path.GetDirectoryName(item.Path)!, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        await MutatePhotoAsync(item, move ? "正在移动图片…" : "正在复制图片…", async () => await PhotoFiles.TransferAsync(item.Path, dialog.FolderName, move), move, move ? "已移动图片" : "已复制图片");
    }
    private async Task RecyclePhotoAsync(PhotoItem item)
    {
        if (_fileOperationBusy || _isLoading) return;
        try { PhotoFiles.RequireRecyclableFile(item.Path); } catch (Exception ex) { ShowToast(ex.Message); return; }
        if (MessageBox.Show(this, $"将这张图片移到 Windows 回收站？\n\n{item.Name}\n{item.Path}\n\n成功后可在回收站中恢复。", "移到回收站", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var owner = new WindowInteropHelper(this).Handle;
        await MutatePhotoAsync(item, "正在移到回收站…", async () =>
        {
            await ShellFiles.RecycleAsync(item.Path, owner); return null;
        }, true, "已移到回收站，可在 Windows 回收站中恢复");
    }
    private async Task MutatePhotoAsync(PhotoItem item, string pending, Func<Task<string?>> operation, bool relocateFavorite, string done)
    {
        if (_fileOperationBusy || _isLoading) return;
        _fileOperationBusy = true; _detailCts.Cancel(); _neighborCts.Cancel(); _thumbCts.Cancel();
        ShowToast(pending); string? selected = item.Path; bool changed = false;
        try
        {
            var target = await operation(); changed = true;
            if (relocateFavorite)
            {
                selected = target;
                try { if (target == null) _favorites.Remove(item.Path); else _favorites.Relocate(item.Path, target); }
                catch (Exception ex) { MessageBox.Show(this, "文件操作已完成，但收藏路径未保存。\n\n" + ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information); }
            }
            ShowToast(done);
        }
        catch (OperationCanceledException) { ShowToast("已取消文件操作"); }
        catch (Exception ex) { MessageBox.Show(this, "文件操作没有完成。\n\n" + ex.Message, "清览", MessageBoxButton.OK, MessageBoxImage.Information); }
        finally { _fileOperationBusy = false; UpdateLibraryNavigation(); }
        if (changed || !File.Exists(item.Path)) await ReloadLibraryAsync(selected);
        else { RequestThumbnails(); if (Preview.Visibility == Visibility.Visible) UpdateFavoriteButton(item); }
    }
    private async Task<bool> HandleLibraryShortcutAsync(KeyEventArgs e)
    {
        if (IsPresentationInput(e.OriginalSource as DependencyObject) || _fileOperationBusy || _isLoading) return false;
        bool viewing = Preview.Visibility == Visibility.Visible || Wall.IsKeyboardFocusWithin;
        if (!viewing || CurrentPhoto is not { } item) return false;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None) { await ToggleFavoriteAsync(item); return true; }
        if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None) { await RenamePhotoAsync(item); return true; }
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None) { await RecyclePhotoAsync(item); return true; }
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyPhoto(item, false); return true; }
        if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { CopyPhoto(item, true); return true; }
        if ((e.Key == Key.System && e.SystemKey == Key.Return && Keyboard.Modifiers == ModifierKeys.Alt)) { if (Preview.Visibility == Visibility.Visible) ToggleInfoPanel(); else ShowPhotoInfo(item); return true; }
        if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { OpenPhotoMenu(item, Preview.Visibility == Visibility.Visible ? ZoomView : Wall, false); return true; }
        return false;
    }
}
