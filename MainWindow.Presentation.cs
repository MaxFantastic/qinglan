using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Qinglan;

public partial class MainWindow
{
    private bool _sortDescending;
    private void InitializePresentation()
    {
        Wall.Square = _settings.Square; NamesBox.IsChecked = _settings.ShowNames;
        SortBox.SelectedIndex = Math.Clamp(_settings.Sort, 0, 2); _sortDescending = _settings.SortDescending;
        UpdateSortDirection(); UpdateFilterCaption();
    }
    private void UpdateSortDirection()
    {
        if (SortDirectionGlyph == null) return;
        SortDirectionGlyph.Data = (Geometry)Resources[_sortDescending ? "IconArrowDown" : "IconArrowUp"];
        SortDirectionButton.ToolTip = _sortDescending ? "当前降序 · 点击改为升序" : "当前升序 · 点击改为降序";
    }
    private void UpdateFilterCaption()
    {
        if (FilterCaption == null) return;
        int active = (FormatBox.SelectedIndex > 0 ? 1 : 0) + (!_favoritesView && RecursiveBox.IsChecked == true ? 1 : 0);
        FilterCaption.Text = active > 0 ? $"筛选 · {active}" : "筛选";
        FilterButton.Foreground = active > 0 ? (Brush)Resources["BlueBrush"] : (Brush)Resources["InkBrush"];
        ClearSearchButton.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
    }
    private void Filters_Click(object sender, RoutedEventArgs e)
    { FilterPanel.Visibility = FilterPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; Reflow(); }
    private void Format_Changed(object sender, SelectionChangedEventArgs e)
    { if (!IsLoaded) return; UpdateFilterCaption(); ApplyFilter(resetScroll: true); }
    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    { FormatBox.SelectedIndex = 0; SearchBox.Clear(); ApplyFilter(resetScroll: true); }
    private void ClearSearch_Click(object sender, RoutedEventArgs e) { SearchBox.Clear(); SearchBox.Focus(); }
    private void SortDirection_Click(object sender, RoutedEventArgs e)
    { _sortDescending = !_sortDescending; UpdateSortDirection(); ApplyFilter(resetScroll: true); }
    private async Task RefreshLibraryAsync()
    {
        foreach (var item in _all) item.Error = null;
        await ReloadLibraryAsync();
    }
    private void RetryThumbnails_Click(object sender, RoutedEventArgs e)
    { foreach (var item in _all) item.Error = null; RequestThumbnails(); UpdateStatus(); }
    private void ToggleInfoPanel()
    {
        if (CurrentPhoto is not { } item || Preview.Visibility != Visibility.Visible) return;
        InfoPanel.Visibility = InfoPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateInfoPanel(item); ZoomView.Focus();
    }
    private void UpdateInfoPanel(PhotoItem item)
    {
        InfoName.Text = item.Name;
        InfoDimensions.Text = item.Width > 0 ? $"{item.Width:N0} × {item.Height:N0}" : "读取中…";
        InfoFormat.Text = item.Extension; InfoSize.Text = GalleryPresentation.Bytes(item.Length);
        InfoDate.Text = item.Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
        InfoFolder.Text = Path.GetDirectoryName(item.Path) ?? item.Path; InfoFolder.ToolTip = item.Path;
        InfoButton.Background = InfoPanel.Visibility == Visibility.Visible ? new SolidColorBrush(Color.FromRgb(56, 65, 82)) : Brushes.Transparent;
    }
    private void CloseInfo_Click(object sender, RoutedEventArgs e) { InfoPanel.Visibility = Visibility.Collapsed; InfoButton.Background = Brushes.Transparent; ZoomView.Focus(); }
    private void CopyInfoPath_Click(object sender, RoutedEventArgs e) { if (CurrentPhoto is { } item) CopyPhoto(item, true); }
    private void RevealInfo_Click(object sender, RoutedEventArgs e)
    { if (CurrentPhoto is { } item) try { ShellFiles.Reveal(item.Path); } catch (Exception ex) { ShowToast(ex.Message); } }
    private void ActualSize_Click(object sender, RoutedEventArgs e) => ZoomView.ActualSize();
    private void Slider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    { if (e.ChangedButton == MouseButton.Left && sender is Slider slider) slider.Focus(); }
    private bool HandlePresentationShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        { BackToGallery(); SearchBox.Focus(); SearchBox.SelectAll(); return true; }
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase)
        {
            if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin)
            { if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Clear(); else Wall.Focus(); return true; }
            return false;
        }
        if (e.Key == Key.Escape && AnimationSeek.IsKeyboardFocusWithin && Preview.Visibility == Visibility.Visible)
        { BackToGallery(); return true; }
        if (Preview.Visibility != Visibility.Visible || Keyboard.Modifiers != ModifierKeys.None || IsPresentationInput(e.OriginalSource as DependencyObject)) return false;
        if (e.Key is Key.D0 or Key.NumPad0) { ZoomView.Fit(); return true; }
        if (e.Key is Key.D1 or Key.NumPad1) { ZoomView.ActualSize(); return true; }
        if (e.Key == Key.I) { ToggleInfoPanel(); return true; }
        return false;
    }
    private static bool IsPresentationInput(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.Primitives.TextBoxBase or ComboBox or Slider) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }
}
