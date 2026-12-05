using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Qinglan;

public enum CanvasBackdrop { Auto = 0, Checkerboard = 1, Light = 2, Dark = 3 }

public sealed class ZoomImageView : FrameworkElement
{
    private static readonly Brush CheckerboardBrush = CreateCheckerboardBrush();
    private static readonly Brush LightBackdropBrush = Freeze(new SolidColorBrush(Color.FromRgb(242, 244, 247)));
    private BitmapSource? _image, _previousImage;
    private double _width = 1, _height = 1, _scale = 1;
    private Vector _pan, _startPan;
    private Point _start;
    private Rect? _openOrigin;
    private bool _fit = true, _hasAlpha;
    private CanvasBackdrop _backdrop = CanvasBackdrop.Auto;
    private int _rotation, _detailVersion;
    private static readonly DependencyProperty OpenProgressProperty = DependencyProperty.Register("OpenProgress", typeof(double), typeof(ZoomImageView), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty DetailProgressProperty = DependencyProperty.Register("DetailProgress", typeof(double), typeof(ZoomImageView), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public event Action<double>? ZoomChanged;
    public event Action<int>? NavigateRequested;
    public bool WheelNavigates { get; set; }
    internal double ZoomPercent => _scale * 100;
    internal int Rotation => _rotation;
    internal Vector PanOffset => _pan;
    internal BitmapSource? CurrentImage => _image;
    public bool ImageHasAlpha => _hasAlpha;
    public CanvasBackdrop Backdrop { get => _backdrop; set { if (_backdrop != value) { _backdrop = value; InvalidateVisual(); } } }
    internal bool IsOpening => HasAnimatedProperties && (double)GetValue(OpenProgressProperty) < 1;
    public event Action? ViewChanged;
    private static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }
    private static Brush CreateCheckerboardBrush()
    {
        var group = new DrawingGroup();
        var light = Freeze(new SolidColorBrush(Color.FromRgb(157, 163, 174)));
        var dark = Freeze(new SolidColorBrush(Color.FromRgb(126, 132, 143)));
        group.Children.Add(new GeometryDrawing(light, null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
        group.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(10, 0, 10, 10))));
        group.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(0, 10, 10, 10))));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 20, 20),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }
    public ZoomImageView()
    {
        Focusable = true; ClipToBounds = true;
        SizeChanged += (_, _) => { if (_fit) Fit(); else InvalidateVisual(); };
        MouseWheel += (_, e) =>
        {
            if (WheelNavigates && (Keyboard.Modifiers & ModifierKeys.Control) == 0 && e.Delta != 0)
            {
                NavigateRequested?.Invoke(e.Delta > 0 ? -1 : 1);
                e.Handled = true;
                return;
            }
            Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this));
            e.Handled = true;
        };
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) { NavigateRequested?.Invoke(-1); e.Handled = true; }
            else if (e.ChangedButton == MouseButton.XButton2) { NavigateRequested?.Invoke(1); e.Handled = true; }
        };
        MouseLeftButtonDown += (_, e) =>
        {
            FinishOpen(); Focus();
            if (e.ClickCount == 2) { if (_fit) { _fit = false; _scale = 1; _pan = default; Update(); } else Fit(); return; }
            _start = e.GetPosition(this); _startPan = _pan; CaptureMouse(); Cursor = Cursors.SizeAll;
        };
        MouseMove += (_, e) => { if (IsMouseCaptured) { _pan = _startPan + (e.GetPosition(this) - _start); _fit = false; InvalidateVisual(); } };
        MouseLeftButtonUp += (_, _) => { ReleaseMouseCapture(); Cursor = Cursors.Arrow; };
    }
    public void SetImage(BitmapSource? image, int width = 0, int height = 0, bool hasAlpha = false)
    {
        ++_detailVersion; _previousImage = null; BeginAnimation(DetailProgressProperty, null); SetValue(DetailProgressProperty, 1.0);
        FinishOpen(); _image = image; _hasAlpha = hasAlpha; _width = width > 0 ? width : image?.PixelWidth ?? 1; _height = height > 0 ? height : image?.PixelHeight ?? 1;
        _rotation = 0; Fit();
    }
    public void UpgradeImage(BitmapSource image, int width, int height, bool? hasAlpha = null)
    {
        double oldWidth = _width;
        bool dimensionsChanged = _width != width || _height != height;
        var old = _image; _image = image; _width = width; _height = height;
        if (hasAlpha.HasValue) _hasAlpha = hasAlpha.Value;
        if (dimensionsChanged)
        {
            if (_fit) Fit();
            else _scale *= oldWidth / width;
        }
        int version = ++_detailVersion;
        if (old != null && old != image && SystemParameters.ClientAreaAnimation)
        {
            _previousImage = old; SetValue(DetailProgressProperty, 1.0);
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(65)) { FillBehavior = FillBehavior.Stop };
            fade.Completed += (_, _) => { if (version == _detailVersion) { _previousImage = null; InvalidateVisual(); } };
            BeginAnimation(DetailProgressProperty, fade);
        }
        else { _previousImage = null; BeginAnimation(DetailProgressProperty, null); }
        Update();
    }
    public void BeginOpen(Rect? origin)
    {
        _openOrigin = origin;
        if (origin == null || !SystemParameters.ClientAreaAnimation || _image == null) { FinishOpen(); return; }
        SetValue(OpenProgressProperty, 1.0);
        BeginAnimation(OpenProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(230))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }
    public void SetAnimationFrame(BitmapSource frame)
    {
        if (_image == frame) return;
        ++_detailVersion; _previousImage = null; BeginAnimation(DetailProgressProperty, null); SetValue(DetailProgressProperty, 1.0);
        _image = frame; InvalidateVisual();
    }
    private void FinishOpen() { BeginAnimation(OpenProgressProperty, null); SetValue(OpenProgressProperty, 1.0); }
    public void Fit()
    {
        _fit = true; _pan = default;
        bool turn = _rotation % 180 != 0;
        _scale = Math.Min(Math.Max(1, ActualWidth - 48) / (turn ? _height : _width), Math.Max(1, ActualHeight - 32) / (turn ? _width : _height));
        Update();
    }
    public void Zoom(double multiplier) => Zoom(multiplier, new Point(ActualWidth / 2, ActualHeight / 2));
    public void ActualSize() { if (_image == null) return; FinishOpen(); _fit = false; _scale = 1; _pan = default; Update(); }
    private void Zoom(double multiplier, Point anchor)
    {
        if (_image == null) return;
        FinishOpen(); var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var oldScale = _scale; _scale = Math.Clamp(_scale * multiplier, .01, 20);
        _pan = anchor - center - (anchor - center - _pan) * (_scale / oldScale);
        _fit = false; Update();
    }
    public void Rotate() => RotateBy(90);
    public void RotateCounterClockwise() => RotateBy(-90);
    private void RotateBy(int delta) { FinishOpen(); _rotation = ((_rotation + delta) % 360 + 360) % 360; Fit(); }
    private Brush? EffectiveBackdropBrush() => _backdrop switch
    {
        CanvasBackdrop.Checkerboard => CheckerboardBrush,
        CanvasBackdrop.Light => LightBackdropBrush,
        CanvasBackdrop.Dark => null,
        _ => _hasAlpha ? CheckerboardBrush : null
    };
    private void Update()
    {
        RenderOptions.SetBitmapScalingMode(this, _scale >= 3.0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        InvalidateVisual();
        ZoomChanged?.Invoke(_image == null ? 0 : _scale * 100);
        ViewChanged?.Invoke();
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_image == null) return;
        double progress = (double)GetValue(OpenProgressProperty);
        var center = new Point(ActualWidth / 2 + _pan.X, ActualHeight / 2 + _pan.Y);
        double expansion = 1;
        if (progress < 1)
        {
            var origin = _openOrigin;
            double start = origin == null ? .97 : Math.Min(origin.Value.Width / Math.Max(1, _width * _scale), origin.Value.Height / Math.Max(1, _height * _scale));
            var startCenter = origin == null ? new Point(center.X, center.Y + 12) : new Point(origin.Value.X + origin.Value.Width / 2, origin.Value.Y + origin.Value.Height / 2);
            center = startCenter + (center - startCenter) * progress;
            expansion = start + (1 - start) * progress;
        }
        var rect = new Rect(-_width / 2, -_height / 2, _width, _height);
        dc.PushOpacity(.65 + .35 * progress);
        if (EffectiveBackdropBrush() is { } backdropBrush)
        {
            var matrix = Matrix.Identity;
            matrix.Rotate(_rotation);
            matrix.Scale(_scale * expansion, _scale * expansion);
            matrix.Translate(center.X, center.Y);
            var clip = new RectangleGeometry(rect) { Transform = new MatrixTransform(matrix) };
            dc.PushClip(clip);
            dc.DrawRectangle(backdropBrush, null, clip.Bounds);
            dc.Pop();
        }
        dc.PushTransform(new TranslateTransform(center.X, center.Y));
        dc.PushTransform(new ScaleTransform(_scale * expansion, _scale * expansion));
        dc.PushTransform(new RotateTransform(_rotation));
        double detail = (double)GetValue(DetailProgressProperty);
        if (_previousImage != null && detail < 1) { dc.DrawImage(_previousImage, rect); dc.PushOpacity(detail); dc.DrawImage(_image, rect); dc.Pop(); }
        else dc.DrawImage(_image, rect);
        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }
}
