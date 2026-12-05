using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Qinglan;

public partial class MainWindow
{
    private readonly DispatcherTimer _animationTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private CancellationTokenSource? _animationLoadCts;
    private AnimationClip? _animationClip;
    private AnimationTimeline? _animationClock;
    private int _shownAnimationFrame = -1;
    private bool _animationUiUpdating, _resumeAnimationOnRestore, _animationIsLoading;
    private static double AnimationNow => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
    private void InitializeAnimationFeatures()
    {
        _animationTimer.Tick += (_, _) => RenderAnimation();
        StateChanged += (_, _) =>
        {
            if (_animationClock == null) return;
            if (WindowState == WindowState.Minimized)
            {
                _resumeAnimationOnRestore = _animationClock.IsPlaying;
                _animationClock.Pause(AnimationNow); _animationTimer.Stop();
            }
            else if (_resumeAnimationOnRestore)
            { _resumeAnimationOnRestore = false; _animationClock.Play(AnimationNow); _animationTimer.Start(); RenderAnimation(); }
        };
    }
    private void StopAnimation()
    {
        _animationTimer.Stop(); _animationLoadCts?.Cancel(); _animationLoadCts?.Dispose(); _animationLoadCts = null;
        _animationClock = null; _animationClip = null; _shownAnimationFrame = -1; _resumeAnimationOnRestore = false; _animationIsLoading = false;
        if (AnimationBar != null) AnimationBar.Visibility = Visibility.Collapsed;
    }
    private async Task StartAnimationAsync(PhotoItem item, int version, CancellationToken token)
    {
        if (!AnimationProbe.Candidate(item.Path) || _closed || token.IsCancellationRequested) return;
        var request = CancellationTokenSource.CreateLinkedTokenSource(token); _animationLoadCts = request; var loadToken = request.Token;
        _animationIsLoading = true;
        _ = AnimationLoadingHintAsync(version, request, loadToken);
        try
        {
            var clip = await AnimationLoader.LoadAsync(item.Path, loadToken);
            if (_closed || loadToken.IsCancellationRequested || version != _previewVersion || Preview.Visibility != Visibility.Visible) return;
            PreviewLoadingHint.Visibility = Visibility.Collapsed;
            if (clip == null) return;
            _animationClip = clip; _animationClock = new(clip.Info.Durations!, clip.Info.TotalCycles);
            _animationClock.SetSpeed(SelectedAnimationSpeed(), AnimationNow);
            _animationUiUpdating = true; AnimationSeek.Maximum = clip.Frames.Length - 1; AnimationSeek.Value = 0; _animationUiUpdating = false;
            AnimationBar.Visibility = Visibility.Visible;
            item.Width = clip.Info.OriginalWidth; item.Height = clip.Info.OriginalHeight;
            UpdateInfoPanel(item);
            bool hasAlpha = PreviewService.DetectTransparency(clip.Frames[0], item.Path);
            ZoomView.UpgradeImage(clip.Frames[0], item.Width, item.Height, hasAlpha);
            string size = clip.Info.Width < item.Width || clip.Info.Height < item.Height ? $" · 播放预览 {clip.Info.Width}×{clip.Info.Height}" : "";
            PreviewDetail.Text = $"{item.Width:N0} × {item.Height:N0} · {item.Extension} 动图 · {clip.Frames.Length:N0} 帧{size}";
            _animationClock.Play(AnimationNow);
            if (WindowState == WindowState.Minimized) { _animationClock.Pause(AnimationNow); _resumeAnimationOnRestore = true; }
            else _animationTimer.Start();
            RenderAnimation();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_closed && !loadToken.IsCancellationRequested && version == _previewVersion)
            {
                PreviewLoadingHint.Visibility = Visibility.Collapsed;
                PreviewDetail.Text += " · 动图暂按首帧显示";
                ShowToast("动图未开始播放：" + ex.Message);
            }
        }
        finally { if (_animationLoadCts == request) _animationIsLoading = false; }
    }
    private async Task AnimationLoadingHintAsync(int version, CancellationTokenSource request, CancellationToken token)
    {
        try
        {
            await Task.Delay(500, token);
            if (!_closed && version == _previewVersion && _animationLoadCts == request && _animationIsLoading && _animationClip == null)
            { PreviewLoadingHint.Text = "正在准备动图…"; PreviewLoadingHint.Visibility = Visibility.Visible; }
        }
        catch (OperationCanceledException) { }
    }
    private static string AnimationTimeText(double milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(milliseconds);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds / 100}";
    }
    private double SelectedAnimationSpeed() => AnimationSpeed.SelectedItem is ComboBoxItem { Tag: string tag } && double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 1;
    private void RenderAnimation()
    {
        if (_animationClock == null || _animationClip == null) return;
        var position = _animationClock.Position(AnimationNow);
        if (_shownAnimationFrame != position.Frame)
        { _shownAnimationFrame = position.Frame; ZoomView.SetAnimationFrame(_animationClip.Frames[position.Frame]); }
        _animationUiUpdating = true; AnimationSeek.Value = position.Frame; _animationUiUpdating = false;
        AnimationFrameText.Text = $"{position.Frame + 1} / {_animationClip.Frames.Length} 帧";
        AnimationTime.Text = $"{AnimationTimeText(position.CycleMs)} / {AnimationTimeText(_animationClock.DurationMs)}";
        AnimationLoopText.Text = _animationClip.Info.TotalCycles == 0 ? "无限循环" : $"第 {position.Cycle + 1}/{_animationClip.Info.TotalCycles} 遍";
        AnimationPlay.Content = _animationClock.IsPlaying ? "暂停" : position.Complete ? "重播" : "播放";
        if (!_animationClock.IsPlaying) _animationTimer.Stop();
    }
    private void ToggleAnimation()
    {
        if (_animationClock == null) return;
        if (_animationClock.IsPlaying) _animationClock.Pause(AnimationNow); else { _animationClock.Play(AnimationNow); _animationTimer.Start(); }
        RenderAnimation();
    }
    private void AnimationPlay_Click(object sender, RoutedEventArgs e) { ToggleAnimation(); ZoomView.Focus(); }
    private void StepAnimation(int delta)
    {
        if (_animationClock == null) return;
        int frame = _animationClock.Position(AnimationNow).Frame;
        _animationClock.Seek(frame + delta, AnimationNow); RenderAnimation();
    }
    private void AnimationPrevious_Click(object sender, RoutedEventArgs e) { StepAnimation(-1); ZoomView.Focus(); }
    private void AnimationNext_Click(object sender, RoutedEventArgs e) { StepAnimation(1); ZoomView.Focus(); }
    private void AnimationSeek_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_animationUiUpdating || _animationClock == null) return;
        _animationClock.Seek((int)Math.Round(e.NewValue), AnimationNow); RenderAnimation();
    }
    private void AnimationSpeed_Changed(object sender, SelectionChangedEventArgs e)
    { if (_animationClock != null) { _animationClock.SetSpeed(SelectedAnimationSpeed(), AnimationNow); RenderAnimation(); } }
    private bool HandleAnimationShortcut(KeyEventArgs e)
    {
        if (Preview.Visibility != Visibility.Visible || _animationClock == null || e.OriginalSource is TextBoxBase || Keyboard.Modifiers != ModifierKeys.None) return false;
        if (e.Key == Key.Space) { ToggleAnimation(); return true; }
        if (e.Key == Key.OemOpenBrackets) { StepAnimation(-1); return true; }
        if (e.Key == Key.OemCloseBrackets) { StepAnimation(1); return true; }
        return false;
    }
}
