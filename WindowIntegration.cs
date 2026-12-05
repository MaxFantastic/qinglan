using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Qinglan;

public static class WindowChromeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyDarkTitleBar(Window window, bool dark)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int)) != 0)
                _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref value, sizeof(int));
        }
        catch { }
    }

    public static void AttachDarkTitleBar(Window window, Func<bool> isDark)
    {
        window.SourceInitialized += (_, _) => ApplyDarkTitleBar(window, isDark());
        ApplyDarkTitleBar(window, isDark());
    }
}

public sealed record WindowBounds(double Width, double Height, double? Left, double? Top, bool Maximized);

public static class WindowPlacement
{
    public static WindowBounds ComputeBounds(UserSettings settings, Rect virtualScreen, Rect workArea, double minWidth, double minHeight)
    {
        double maxWidth = Math.Max(minWidth, virtualScreen.Width > 0 ? virtualScreen.Width : workArea.Width);
        double maxHeight = Math.Max(minHeight, virtualScreen.Height > 0 ? virtualScreen.Height : workArea.Height);

        double width = IsValidSize(settings.WindowWidth)
            ? Math.Clamp(settings.WindowWidth!.Value, minWidth, maxWidth)
            : Math.Clamp(workArea.Width * .94, minWidth, 1280);

        double height = IsValidSize(settings.WindowHeight)
            ? Math.Clamp(settings.WindowHeight!.Value, minHeight, maxHeight)
            : Math.Max(minHeight, Math.Min(850, workArea.Height * .94));

        double? left = null, top = null;
        if (IsFinite(settings.WindowLeft) && IsFinite(settings.WindowTop))
        {
            double l = settings.WindowLeft!.Value, t = settings.WindowTop!.Value;
            var titleBar = new Rect(l, t, width, 60);
            var overlap = Rect.Intersect(titleBar, virtualScreen);
            if (!overlap.IsEmpty && overlap.Width >= 120 && overlap.Height >= 30 && t >= virtualScreen.Top - 8)
            {
                left = l;
                top = t;
            }
        }

        return new WindowBounds(width, height, left, top, settings.WindowMaximized == true);
    }

    private static bool IsValidSize(double? value) => value.HasValue && double.IsFinite(value.Value) && value.Value > 0;
    private static bool IsFinite(double? value) => value.HasValue && double.IsFinite(value.Value);
}
