using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Qinglan;

public sealed class FilmstripView : FrameworkElement
{
    private const double TileSize = 54;
    private const double Gap = 8;
    private const double PaddingX = 10;

    private IReadOnlyList<PhotoItem> _items = [];
    private int _selectedIndex = -1;
    private int _hoverIndex = -1;
    private double _scrollOffset;

    private static readonly Brush TileBgBrush = Freeze(new SolidColorBrush(Color.FromRgb(42, 45, 52)));
    private static readonly Pen SelectedPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(70, 159, 255)), 2.2));
    private static readonly Pen HoverPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), 1.2));
    private static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }

    public BitmapLru? Images { get; set; }
    public event Action<int>? ItemClicked;
    public event Action<IReadOnlyList<PhotoItem>>? VisibleItemsChanged;

    public IReadOnlyList<PhotoItem> Items
    {
        get => _items;
        set { _items = value ?? []; ClampScroll(); InvalidateVisual(); NotifyVisible(); }
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set { _selectedIndex = value; EnsureSelectedVisible(); InvalidateVisual(); }
    }

    public FilmstripView()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => { ClampScroll(); EnsureSelectedVisible(); InvalidateVisual(); NotifyVisible(); };
        MouseWheel += (_, e) =>
        {
            ScrollBy(-e.Delta * 0.65);
            e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            int hit = HitTest(e.GetPosition(this).X);
            if (_hoverIndex != hit)
            {
                _hoverIndex = hit;
                Cursor = hit >= 0 ? Cursors.Hand : Cursors.Arrow;
                InvalidateVisual();
            }
        };
        MouseLeave += (_, _) =>
        {
            if (_hoverIndex != -1) { _hoverIndex = -1; Cursor = Cursors.Arrow; InvalidateVisual(); }
        };
        MouseLeftButtonDown += (_, e) =>
        {
            int hit = HitTest(e.GetPosition(this).X);
            if (hit >= 0) { ItemClicked?.Invoke(hit); e.Handled = true; }
        };
    }

    private double Step => TileSize + Gap;
    private double ContentWidth => _items.Count == 0 ? 0 : PaddingX * 2 + _items.Count * TileSize + (_items.Count - 1) * Gap;
    private double MaxScroll => Math.Max(0, ContentWidth - Math.Max(1, ActualWidth));

    private void ClampScroll() => _scrollOffset = Math.Clamp(_scrollOffset, 0, MaxScroll);

    private void ScrollBy(double delta)
    {
        double next = Math.Clamp(_scrollOffset + delta, 0, MaxScroll);
        if (Math.Abs(next - _scrollOffset) < .5) return;
        _scrollOffset = next;
        InvalidateVisual();
        NotifyVisible();
    }

    public void EnsureSelectedVisible()
    {
        if (_selectedIndex < 0 || _selectedIndex >= _items.Count || ActualWidth < 1) return;
        double tileCenter = PaddingX + _selectedIndex * Step + TileSize / 2;
        double desired = Math.Clamp(tileCenter - ActualWidth / 2, 0, MaxScroll);
        if (Math.Abs(desired - _scrollOffset) > 2)
        {
            _scrollOffset = desired;
            NotifyVisible();
        }
    }

    public IReadOnlyList<PhotoItem> GetVisibleWindow(int paddingCount = 6)
    {
        if (_items.Count == 0 || ActualWidth < 1) return [];
        int first = Math.Max(0, (int)Math.Floor((_scrollOffset - PaddingX) / Step) - paddingCount);
        int last = Math.Min(_items.Count - 1, (int)Math.Floor((_scrollOffset + ActualWidth - PaddingX) / Step) + paddingCount);
        if (last < first) return [];
        var list = new List<PhotoItem>(last - first + 1);
        for (int i = first; i <= last; i++) list.Add(_items[i]);
        return list;
    }

    private void NotifyVisible()
    {
        if (IsVisible) VisibleItemsChanged?.Invoke(GetVisibleWindow());
    }

    private int HitTest(double x)
    {
        if (_items.Count == 0) return -1;
        double contentX = x + _scrollOffset - PaddingX;
        if (contentX < 0) return -1;
        int idx = (int)(contentX / Step);
        if (idx < 0 || idx >= _items.Count) return -1;
        return (contentX - idx * Step) <= TileSize ? idx : -1;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_items.Count == 0 || ActualWidth < 1 || ActualHeight < 1) return;

        double y = Math.Max(0, (ActualHeight - TileSize) / 2);
        int first = Math.Max(0, (int)Math.Floor((_scrollOffset - PaddingX) / Step));
        int last = Math.Min(_items.Count - 1, (int)Math.Ceiling((_scrollOffset + ActualWidth - PaddingX) / Step));

        for (int i = first; i <= last; i++)
        {
            double x = PaddingX + i * Step - _scrollOffset;
            var rect = new Rect(x, y, TileSize, TileSize);
            dc.PushClip(new RectangleGeometry(rect, 7, 7));
            dc.DrawRectangle(TileBgBrush, null, rect);
            var bmp = Images?.Get(_items[i].Path);
            if (bmp != null)
            {
                double scale = Math.Max(rect.Width / bmp.PixelWidth, rect.Height / bmp.PixelHeight);
                var target = new Rect(rect.X + (rect.Width - bmp.PixelWidth * scale) / 2, rect.Y + (rect.Height - bmp.PixelHeight * scale) / 2, bmp.PixelWidth * scale, bmp.PixelHeight * scale);
                dc.DrawImage(bmp, target);
            }
            dc.Pop();

            if (i == _selectedIndex)
                dc.DrawRoundedRectangle(null, SelectedPen, new Rect(rect.X - 1, rect.Y - 1, rect.Width + 2, rect.Height + 2), 8, 8);
            else if (i == _hoverIndex)
                dc.DrawRoundedRectangle(null, HoverPen, rect, 7, 7);
        }
    }
}
