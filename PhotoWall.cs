using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Qinglan;

public sealed record WallEntry(PhotoItem Item, int Index, Rect Bounds, int Column);
public sealed record WallAnchor(string Path, double Offset);

public sealed class WallLayout
{
    public List<WallEntry> Entries { get; } = [];
    public List<WallEntry>[] Columns { get; private set; } = [];
    public double Height { get; private set; }
    public void Build(IReadOnlyList<PhotoItem> items, double width, double preferredWidth, bool square)
    {
        Entries.Clear();
        if (width < 1 || items.Count == 0) { Height = 0; Columns = []; return; }
        const double gap = 8;
        int count = Math.Clamp((int)Math.Floor((width + gap) / (preferredWidth + gap)), 1, 12);
        double columnWidth = (width - gap * (count - 1)) / count;
        double[] bottoms = new double[count];
        Columns = Enumerable.Range(0, count).Select(_ => new List<WallEntry>()).ToArray();
        for (int i = 0; i < items.Count; i++)
        {
            int column = square ? i % count : Array.IndexOf(bottoms, bottoms.Min());
            double height = square ? columnWidth : Math.Clamp(columnWidth / items[i].Ratio, 60, 1400);
            var entry = new WallEntry(items[i], i, new Rect(column * (columnWidth + gap), bottoms[column], columnWidth, height), column);
            Entries.Add(entry); Columns[column].Add(entry); bottoms[column] += height + gap;
        }
        Height = Math.Max(0, bottoms.Max() - gap);
    }
    public IEnumerable<WallEntry> Query(double top, double bottom)
    {
        foreach (var column in Columns)
        {
            int lo = 0, hi = column.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (column[mid].Bounds.Bottom < top) lo = mid + 1; else hi = mid; }
            for (int i = lo; i < column.Count && column[i].Bounds.Top <= bottom; i++) yield return column[i];
        }
    }
}

public sealed class PhotoWall : FrameworkElement
{
    public readonly WallLayout Layout = new();
    public IReadOnlyList<PhotoItem> Items { get; set; } = [];
    public BitmapLru Images { get; } = new(48L * 1024 * 1024);
    public bool Square { get; set; }
    public bool ShowNames { get; set; }
    public double PreferredWidth { get; set; } = 210;
    public double Offset { get; private set; }
    public double ViewHeight { get; private set; } = 700;
    public int SelectedIndex { get; private set; } = -1;
    private readonly HashSet<int> _selected = [];
    private int _anchorIndex = -1;
    public IReadOnlyCollection<int> SelectedIndices => _selected;
    public int SelectionCount => _selected.Count;
    public Brush Placeholder { get; set; } = new SolidColorBrush(Color.FromRgb(230, 232, 237));
    public Brush ForegroundBrush { get; set; } = new SolidColorBrush(Color.FromRgb(100, 105, 115));
    public event Action<PhotoItem>? OpenRequested;
    public event Action<int>? SelectionChanged;
    public event Action? MultiSelectionChanged;
    public event Action<PhotoItem?>? HoverChanged;
    public event Action<PhotoItem>? ContextRequested;
    public event Action? ViewChanged;
    private WallEntry? _hover;
    private readonly ToolTip _tip = new();
    private readonly Typeface _typeface = new("Microsoft YaHei UI");
    private static readonly Brush SelectedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0, 122, 255)));
    private static readonly Pen SelectedPen = Freeze(new Pen(SelectedBrush, 2.5));
    private static readonly Brush NameShade = Freeze(new LinearGradientBrush(new GradientStopCollection { new(Colors.Transparent, 0), new(Color.FromArgb(170, 0, 0, 0), 1) }, new Point(0, 0), new Point(0, 1)));
    private static readonly Brush BadgeBrush = Freeze(new SolidColorBrush(Color.FromArgb(180, 28, 29, 33)));
    private static readonly Geometry Heart = Freeze(Geometry.Parse("M12,21 C10,19 3,14 3,8 C3,2 10,2 12,7 C14,2 21,2 21,8 C21,14 14,19 12,21 Z"));
    private static readonly Geometry CheckMark = Freeze(Geometry.Parse("M6,12 L10.5,16.5 L18,7.5"));
    private static readonly Pen CheckPen = Freeze(new Pen(Brushes.White, 2.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round });
    private static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }
    public PhotoWall()
    {
        Focusable = true; SnapsToDevicePixels = true; ToolTip = _tip;
        SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > .5) Rebuild(); };
        MouseMove += (_, e) =>
        {
            var point = e.GetPosition(this);
            var hit = Layout.Query(point.Y, point.Y).FirstOrDefault(entry => entry.Bounds.Contains(point));
            if (_hover?.Index == hit?.Index) return;
            _hover = hit;
            HoverChanged?.Invoke(hit?.Item);
            _tip.Content = hit == null ? null : hit.Item.Name + (hit.Item.Error != null ? "\n" + hit.Item.Error : hit.Item.Width > 0 ? $"\n{hit.Item.Width} × {hit.Item.Height} · {hit.Item.Extension}" : "") + "\n" + (hit.Item.DisplayPath ?? hit.Item.Path);
            Cursor = hit == null ? Cursors.Arrow : Cursors.Hand;
            InvalidateVisual();
        };
        MouseLeave += (_, _) => { _hover = null; HoverChanged?.Invoke(null); _tip.IsOpen = false; _tip.Content = null; Cursor = Cursors.Arrow; InvalidateVisual(); };
        MouseLeftButtonDown += (_, e) =>
        {
            Focus(); var point = e.GetPosition(this);
            var hit = Layout.Query(point.Y, point.Y).FirstOrDefault(entry => entry.Bounds.Contains(point));
            if (hit == null) return;
            var mods = Keyboard.Modifiers;
            if (e.ClickCount == 2 && mods == ModifierKeys.None)
            {
                Select(hit.Index);
                OpenRequested?.Invoke(hit.Item);
                e.Handled = true;
                return;
            }
            if ((mods & ModifierKeys.Shift) != 0 && _anchorIndex >= 0 && _anchorIndex < Items.Count)
                SelectRange(_anchorIndex, hit.Index, (mods & ModifierKeys.Control) != 0);
            else if ((mods & ModifierKeys.Control) != 0)
                ToggleSelection(hit.Index);
            else
                Select(hit.Index);
            e.Handled = true;
        };
        MouseRightButtonDown += (_, e) =>
        {
            Focus(); var point = e.GetPosition(this);
            var hit = Layout.Query(point.Y, point.Y).FirstOrDefault(entry => entry.Bounds.Contains(point));
            if (hit == null) return;
            if (!_selected.Contains(hit.Index)) Select(hit.Index);
            else { SelectedIndex = hit.Index; InvalidateVisual(); }
            _tip.IsOpen = false; ContextRequested?.Invoke(hit.Item); e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (Items.Count == 0) return;
            int selected = SelectedIndex < 0 ? 0 : SelectedIndex;
            int columns = Math.Max(1, Layout.Columns.Length);
            switch (e.Key)
            {
                case Key.Right: selected++; break;
                case Key.Left: selected--; break;
                case Key.Down: selected = StepColumn(selected, 1, columns); break;
                case Key.Up: selected = StepColumn(selected, -1, columns); break;
                case Key.Home: selected = 0; break;
                case Key.End: selected = Items.Count - 1; break;
                case Key.Enter: case Key.Space: OpenRequested?.Invoke(Items[Math.Clamp(selected, 0, Items.Count - 1)]); e.Handled = true; return;
                default: return;
            }
            Select(Math.Clamp(selected, 0, Items.Count - 1), true); e.Handled = true;
        };
    }
    private int StepColumn(int index, int delta, int columns)
    {
        if (Square || Layout.Columns.Length <= 1) return index + delta * columns;
        var entry = Layout.Entries.ElementAtOrDefault(index);
        if (entry == null || entry.Column < 0 || entry.Column >= Layout.Columns.Length) return index + delta * columns;
        var col = Layout.Columns[entry.Column];
        int pos = col.FindIndex(c => c.Index == index);
        if (pos < 0) return index + delta * columns;
        int nextPos = Math.Clamp(pos + delta, 0, col.Count - 1);
        return col[nextPos].Index;
    }
    public void Select(int index, bool ensureVisible = false)
    {
        SelectedIndex = index;
        _selected.Clear();
        if (index >= 0 && index < Items.Count) { _selected.Add(index); _anchorIndex = index; }
        else _anchorIndex = -1;
        InvalidateVisual();
        if (ensureVisible && index >= 0) SelectionChanged?.Invoke(index);
        MultiSelectionChanged?.Invoke();
    }
    public void ToggleSelection(int index)
    {
        if (index < 0 || index >= Items.Count) return;
        if (!_selected.Remove(index)) _selected.Add(index);
        SelectedIndex = _selected.Contains(index) ? index : (_selected.Count > 0 ? _selected.First() : -1);
        _anchorIndex = index;
        InvalidateVisual();
        MultiSelectionChanged?.Invoke();
    }
    public void SelectRange(int from, int to, bool additive)
    {
        if (Items.Count == 0) return;
        int start = Math.Clamp(Math.Min(from, to), 0, Items.Count - 1);
        int end = Math.Clamp(Math.Max(from, to), 0, Items.Count - 1);
        if (!additive) _selected.Clear();
        for (int i = start; i <= end; i++) _selected.Add(i);
        SelectedIndex = Math.Clamp(to, 0, Items.Count - 1);
        InvalidateVisual();
        MultiSelectionChanged?.Invoke();
    }
    public void SelectAll()
    {
        _selected.Clear();
        for (int i = 0; i < Items.Count; i++) _selected.Add(i);
        if (SelectedIndex < 0 && Items.Count > 0) SelectedIndex = 0;
        _anchorIndex = Math.Max(0, SelectedIndex);
        InvalidateVisual();
        MultiSelectionChanged?.Invoke();
    }
    public void ClearMultiSelection() => Select(SelectedIndex >= 0 && SelectedIndex < Items.Count ? SelectedIndex : (Items.Count > 0 ? 0 : -1));
    public void SetViewport(double offset, double height)
    {
        Offset = offset; ViewHeight = Math.Max(1, height); InvalidateVisual(); ViewChanged?.Invoke();
    }
    public void Rebuild()
    {
        _hover = null; _tip.IsOpen = false; _tip.Content = null; Cursor = Cursors.Arrow;
        Layout.Build(Items, Math.Max(0, ActualWidth), PreferredWidth, Square);
        Height = Math.Max(1, Layout.Height); InvalidateVisual(); ViewChanged?.Invoke();
    }
    public WallAnchor? CaptureAnchor(double offset)
    {
        var entry = Layout.Query(offset, offset + ViewHeight).OrderBy(e => Math.Abs(e.Bounds.Top - offset)).FirstOrDefault();
        return entry == null ? null : new(entry.Item.Path, offset - entry.Bounds.Top);
    }
    public double RestoreAnchor(WallAnchor? anchor) => anchor == null ? Offset : Math.Max(0, (Layout.Entries.FirstOrDefault(e => e.Item.Path == anchor.Path)?.Bounds.Top ?? Offset) + anchor.Offset);
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        foreach (var entry in Layout.Query(Offset - 30, Offset + ViewHeight + 30))
        {
            var rect = entry.Bounds;
            dc.PushClip(new RectangleGeometry(rect, 12, 12));
            dc.DrawRectangle(Placeholder, null, rect);
            var bitmap = Images.Get(entry.Item.Path);
            if (bitmap != null)
            {
                double sx = rect.Width / bitmap.PixelWidth, sy = rect.Height / bitmap.PixelHeight;
                double scale = Square ? Math.Max(sx, sy) : Math.Min(sx, sy);
                var target = new Rect(rect.X + (rect.Width - bitmap.PixelWidth * scale) / 2, rect.Y + (rect.Height - bitmap.PixelHeight * scale) / 2, bitmap.PixelWidth * scale, bitmap.PixelHeight * scale);
                dc.DrawImage(bitmap, target);
            }
            else
            {
                var text = Text(entry.Item.Error == null ? entry.Item.Extension : "无法预览", 13, ForegroundBrush, rect.Width - 20);
                dc.DrawText(text, new Point(rect.X + Math.Max(8, (rect.Width - text.Width) / 2), rect.Y + (rect.Height - text.Height) / 2));
            }
            bool isSelected = _selected.Contains(entry.Index) || entry.Index == SelectedIndex;
            if (ShowNames || _hover?.Index == entry.Index || isSelected)
            {
                dc.DrawRectangle(NameShade, null, new Rect(rect.X, rect.Bottom - 55, rect.Width, 55));
                dc.DrawText(Text(entry.Item.Name, 11, Brushes.White, rect.Width - 20), new Point(rect.X + 10, rect.Bottom - 26));
            }
            if (entry.Item.IsFavorite)
            {
                var badge = new Rect(rect.Right - 32, rect.Y + 8, 24, 24);
                dc.DrawRoundedRectangle(BadgeBrush, null, badge, 12, 12);
                dc.PushTransform(new TranslateTransform(badge.X + 4, badge.Y + 3)); dc.PushTransform(new ScaleTransform(2.0 / 3, 2.0 / 3));
                dc.DrawGeometry(Brushes.White, null, Heart); dc.Pop(); dc.Pop();
            }
            if (_selected.Count > 1 && isSelected)
            {
                var check = new Rect(rect.X + 8, rect.Y + 8, 22, 22);
                dc.DrawRoundedRectangle(SelectedBrush, null, check, 11, 11);
                dc.PushTransform(new TranslateTransform(check.X + 2, check.Y + 2)); dc.PushTransform(new ScaleTransform(0.75, 0.75));
                dc.DrawGeometry(null, CheckPen, CheckMark); dc.Pop(); dc.Pop();
            }
            dc.Pop();
            if (isSelected) dc.DrawRoundedRectangle(null, SelectedPen, rect, 12, 12);
        }
    }
    private FormattedText Text(string value, double size, Brush brush, double width) => new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _typeface, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
    { MaxTextWidth = Math.Max(1, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
}
