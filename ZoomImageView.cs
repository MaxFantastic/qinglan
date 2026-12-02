using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Qinglan;

public sealed class ZoomImageView : FrameworkElement
{
    private BitmapSource? _image, _previousImage;
    private double _width = 1, _height = 1, _scale = 1;
    private Vector _pan, _startPan;
    private Point _start;
    private Rect? _openOrigin;
    private bool _fit = true;
    private int _rotation, _detailVersion;
    private static readonly DependencyProperty OpenProgressProperty = DependencyProperty.Register("OpenProgress", typeof(double), typeof(ZoomImageView), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty DetailProgressProperty = DependencyProperty.Register("DetailProgress", typeof(double), typeof(ZoomImageView), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public event Action<double>? ZoomChanged;
    internal double ZoomPercent => _scale * 100;
    internal int Rotation => _rotation;
    internal Vector PanOffset => _pan;
    internal BitmapSource? CurrentImage => _image;
    internal bool IsOpening => HasAnimatedProperties && (double)GetValue(OpenProgressProperty) < 1;
    public event Action? ViewChanged;
    public ZoomImageView()
    {
        Focusable = true; ClipToBounds = true;
        SizeChanged += (_, _) => { if (_fit) Fit(); else InvalidateVisual(); };
        MouseWheel += (_, e) => { Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this)); e.Handled = true; };
        MouseLeftButtonDown += (_, e) =>
        {
            FinishOpen(); Focus();
            if (e.ClickCount == 2) { if (_fit) { _fit = false; _scale = 1; _pan = default; Update(); } else Fit(); return; }
            _start = e.GetPosition(this); _startPan = _pan; CaptureMouse(); Cursor = Cursors.SizeAll;
        };
        MouseMove += (_, e) => { if (IsMouseCaptured) { _pan = _startPan + (e.GetPosition(this) - _start); _fit = false; InvalidateVisual(); } };
        MouseLeftButtonUp += (_, _) => { ReleaseMouseCapture(); Cursor = Cursors.Arrow; };
    }
    public void SetImage(BitmapSource? image, int width = 0, int height = 0)
    {
        ++_detailVersion; _previousImage = null; BeginAnimation(DetailProgressProperty, null); SetValue(DetailProgressProperty, 1.0);
        FinishOpen(); _image = image; _width = width > 0 ? width : image?.PixelWidth ?? 1; _height = height > 0 ? height : image?.PixelHeight ?? 1;
        _rotation = 0; Fit();
    }
    public void UpgradeImage(BitmapSource image, int width, int height)
    {
        double oldWidth = _width;
        bool dimensionsChanged = _width != width || _height != height;
        var old = _image; _image = image; _width = width; _height = height;
        if (dimensionsChanged)
        {
            if (_fit) Fit();
            else _scale *= oldWidth / width;
        }
        int version = ++_detailVersion;
        if (old != null && old != image && SystemParameters.ClientAreaAnimation)
        {
            _previousImage = old; SetValue(DetailProgressProperty, 1.0);
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop };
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
    public void Rotate() { FinishOpen(); _rotation = (_rotation + 90) % 360; Fit(); }
    private void Update() { InvalidateVisual(); ZoomChanged?.Invoke(_image == null ? 0 : _scale * 100); ViewChanged?.Invoke(); }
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
        dc.PushOpacity(.65 + .35 * progress);
        dc.PushTransform(new TranslateTransform(center.X, center.Y));
        dc.PushTransform(new ScaleTransform(_scale * expansion, _scale * expansion));
        dc.PushTransform(new RotateTransform(_rotation));
        var rect = new Rect(-_width / 2, -_height / 2, _width, _height);
        double detail = (double)GetValue(DetailProgressProperty);
        if (_previousImage != null && detail < 1) { dc.DrawImage(_previousImage, rect); dc.PushOpacity(detail); dc.DrawImage(_image, rect); dc.Pop(); }
        else dc.DrawImage(_image, rect);
        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }
}
