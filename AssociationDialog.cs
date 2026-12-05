using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Qinglan;

public sealed class AssociationDialog : Window
{
    private readonly Dictionary<string, (CheckBox Check, TextBlock Status)> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _executable;
    private readonly TextBlock _summary = new(), _status = new(), _location = new();
    private readonly Button _save = new(), _defaults = new();
    private bool _busy;
    internal FrameworkElement LayoutRoot => (FrameworkElement)Content;
    internal FrameworkElement FooterButtons { get; private set; } = null!;
    internal ScrollViewer FormatScroller { get; private set; } = null!;
    internal int SelectedCount => _rows.Values.Count(row => row.Check.IsChecked == true);
    public AssociationDialog(Window owner)
    {
        if (owner.IsLoaded) Owner = owner;
        Title = "图片格式关联 · 清览"; Width = 740; MinWidth = 650; MinHeight = 560;
        Height = Math.Max(MinHeight, Math.Min(760, SystemParameters.WorkArea.Height * .9));
        WindowStartupLocation = WindowStartupLocation.CenterOwner; FontFamily = owner.FontFamily; FontSize = 13;
        Resources.MergedDictionaries.Add(owner.Resources);
        SetResourceReference(BackgroundProperty, "PageBrush"); SetResourceReference(ForegroundProperty, "InkBrush");
        bool isDark = owner.Resources["PageBrush"] is SolidColorBrush b && b.Color.R < 64;
        WindowChromeHelper.AttachDarkTitleBar(this, () => isDark);
        _executable = Environment.ProcessPath ?? throw new IOException("无法确定当前清览程序的位置。");
        var root = new Grid { Margin = new Thickness(26) }; Content = root;
        root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new StackPanel(); root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "图片格式关联", FontSize = 25, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        header.Children.Add(Label("选择清览可以打开的格式，再到 Windows 设置将所需格式设为默认。", 0, 0, 0, 9));
        _location.FontSize = 11; _location.TextWrapping = TextWrapping.Wrap; _location.Margin = new Thickness(0, 0, 0, 14); _location.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); header.Children.Add(_location);
        var choices = new DockPanel { Margin = new Thickness(0, 0, 0, 12) }; header.Children.Add(choices);
        var tools = new StackPanel { Orientation = Orientation.Horizontal }; DockPanel.SetDock(tools, Dock.Right); choices.Children.Add(tools);
        foreach (var (caption, mode) in new[] { ("常用格式", 0), ("全选", 1), ("清空选择", 2) })
        {
            var button = new Button { Content = caption, Style = (Style)FindResource("SmallButton"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 6, 10, 6), FontSize = 12 };
            button.Click += (_, _) => { foreach (var format in FileAssociations.Formats) _rows[format.Extension].Check.IsChecked = mode == 1 || mode == 0 && format.Common; UpdateSelection(); };
            tools.Children.Add(button);
        }
        _summary.VerticalAlignment = VerticalAlignment.Center; _summary.FontSize = 12; choices.Children.Add(_summary);
        var list = new StackPanel(); var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 10, 0) };
        FormatScroller = scroll;
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        var registered = FileAssociations.ReadRegistered(Registry.CurrentUser).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in FileAssociations.Formats.GroupBy(f => f.Group))
        {
            var caption = Label(group.Key, 0, 12, 0, 8); caption.FontWeight = FontWeights.SemiBold; caption.FontSize = 12; list.Children.Add(caption);
            var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 0, 3) }; card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            var groupRows = new StackPanel(); card.Child = groupRows; list.Children.Add(card);
            foreach (var format in group)
            {
                var row = new Grid { MinHeight = 37 };
                row.ColumnDefinitions.Add(new() { Width = new GridLength(100) }); row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new() { Width = new GridLength(220) });
                var check = new CheckBox { Content = format.Extension, IsChecked = registered.Count > 0 ? registered.Contains(format.Extension) : format.Common, VerticalAlignment = VerticalAlignment.Center, ToolTip = format.Description };
                row.Children.Add(check); var description = new TextBlock { Text = format.Description, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }; Grid.SetColumn(description, 1); row.Children.Add(description);
                var status = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right }; Grid.SetColumn(status, 2); row.Children.Add(status);
                _rows.Add(format.Extension, (check, status)); check.Checked += (_, _) => UpdateSelection(); check.Unchecked += (_, _) => UpdateSelection();
                groupRows.Children.Add(row);
            }
        }
        var footer = new StackPanel { Margin = new Thickness(0, 16, 0, 0) }; Grid.SetRow(footer, 2); root.Children.Add(footer);
        footer.Children.Add(Label("关联仅对当前 Windows 用户生效。请将程序放在固定文件夹；移动或更换版本后，重新保存即可更新路径。", 0, 0, 0, 7));
        var note = Label("取消勾选会减少“打开方式”中的候选格式；已设的默认应用请在 Windows 设置中更改。", 0, 0, 0, 7); note.FontSize = 11; footer.Children.Add(note);
        _status.TextWrapping = TextWrapping.Wrap; _status.FontSize = 12; _status.MinHeight = 24; _status.Margin = new Thickness(0, 0, 0, 10); footer.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; footer.Children.Add(buttons);
        FooterButtons = buttons;
        var close = new Button { Content = "关闭", IsCancel = true, Padding = new Thickness(15, 9, 15, 9), Margin = new Thickness(0, 0, 8, 0) }; buttons.Children.Add(close);
        _save.Content = "仅添加到打开方式"; _save.Padding = new Thickness(14, 9, 14, 9); _save.Margin = new Thickness(0, 0, 8, 0); _save.Click += async (_, _) => await SaveAsync(false); buttons.Children.Add(_save);
        _defaults.Content = "保存并设置默认…"; _defaults.Padding = new Thickness(15, 9, 15, 9); _defaults.Foreground = Brushes.White; _defaults.SetResourceReference(BackgroundProperty, "BlueBrush"); _defaults.BorderThickness = new Thickness(0); _defaults.Click += async (_, _) => await SaveAsync(true); buttons.Children.Add(_defaults);
        Activated += (_, _) => RefreshStatus(); Closing += (_, e) => { if (_busy) e.Cancel = true; };
        UpdateSelection(); RefreshStatus();
    }
    private TextBlock Label(string text, double left, double top, double right, double bottom)
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(left, top, right, bottom), FontSize = 12 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); return label;
    }
    private void UpdateSelection()
    {
        _summary.Text = $"已勾选 {SelectedCount} / {FileAssociations.Formats.Count} 种格式";
        _save.IsEnabled = _defaults.IsEnabled = !_busy && SelectedCount > 0;
    }
    private void RefreshStatus()
    {
        try
        {
            var registered = FileAssociations.ReadRegistered(Registry.CurrentUser).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? old = FileAssociations.ReadExecutable(Registry.CurrentUser);
            _location.Text = "当前程序：" + _executable + (old != null && !old.Equals(_executable, StringComparison.OrdinalIgnoreCase) ? "\n此前关联的程序在其他位置，保存后将更新到当前版本。" : ""); _location.ToolTip = _executable;
            foreach (var pair in _rows)
            {
                var handler = FileAssociations.QueryDefault(pair.Key); bool ours = handler.ProgId?.Equals(FileAssociations.ProgId, StringComparison.OrdinalIgnoreCase) == true;
                pair.Value.Status.Text = ours ? "默认：清览" : (registered.Contains(pair.Key) ? "已添加 · " : "") + "默认：" + (string.IsNullOrWhiteSpace(handler.Name) ? "未获取" : handler.Name);
                pair.Value.Status.ToolTip = pair.Value.Status.Text; pair.Value.Status.SetResourceReference(TextBlock.ForegroundProperty, ours ? "BlueBrush" : "MutedBrush");
            }
        }
        catch (Exception ex) { _status.Text = "暂时无法读取关联状态：" + ex.Message; }
    }
    private async Task SaveAsync(bool openSettings)
    {
        if (_busy || SelectedCount == 0) return;
        var selected = _rows.Where(pair => pair.Value.Check.IsChecked == true).Select(pair => pair.Key).ToArray();
        _busy = true; LayoutRoot.IsEnabled = false; UpdateSelection(); _status.Text = "正在保存关联选项…";
        try
        {
            await Task.Run(() => FileAssociations.Register(Registry.CurrentUser, _executable, selected));
            RefreshStatus(); _status.Text = $"已保存 {selected.Length} 种格式。默认应用以 Windows 设置中的选择为准。";
            if (openSettings)
            {
                try { FileAssociations.OpenDefaultSettings(); }
                catch (Exception ex) { _status.Text += "\n系统设置未打开，请手动进入“设置 → 应用 → 默认应用”搜索“清览”。"; _status.ToolTip = ex.Message; }
            }
        }
        catch (Exception ex) { _status.Text = "保存未完成：" + ex.Message; }
        finally { _busy = false; LayoutRoot.IsEnabled = true; UpdateSelection(); }
    }
}
