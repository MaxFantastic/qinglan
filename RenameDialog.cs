using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qinglan;

public sealed class RenameDialog : Window
{
    public string Stem { get; private set; } = "";
    public RenameDialog(Window owner, PhotoItem item)
    {
        Owner = owner; Title = "重命名图片"; Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; FontFamily = owner.FontFamily; FontSize = 13;
        Background = (Brush)owner.Resources["SurfaceBrush"]; Foreground = (Brush)owner.Resources["InkBrush"];
        bool isDark = owner.Resources["PageBrush"] is SolidColorBrush b && b.Color.R < 64;
        WindowChromeHelper.AttachDarkTitleBar(this, () => isDark);
        var panel = new StackPanel { Margin = new Thickness(24) }; Content = panel;
        panel.Children.Add(new TextBlock { Text = "重命名图片", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 18) });
        panel.Children.Add(new TextBlock { Text = "图片名称", Margin = new Thickness(0, 0, 0, 7) });
        var box = new TextBox { Text = Path.GetFileNameWithoutExtension(item.Path), Padding = new Thickness(10, 9, 10, 9), Background = Background, Foreground = Foreground, FontSize = 14 };
        panel.Children.Add(box);
        panel.Children.Add(new TextBlock { Text = $"扩展名 {Path.GetExtension(item.Path)} 会保留", Opacity = .6, Margin = new Thickness(0, 9, 0, 6) });
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, MinHeight = 22 }; panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(18, 9, 18, 9), Margin = new Thickness(0, 0, 10, 0) };
        var accept = new Button { Content = "保存名称", IsDefault = true, Padding = new Thickness(18, 9, 18, 9), Background = new SolidColorBrush(Color.FromRgb(0, 122, 255)), Foreground = Brushes.White };
        accept.Click += (_, _) =>
        {
            try
            {
                string target = PhotoFiles.RenameTarget(item.Path, box.Text);
                if (!item.Path.Equals(target, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target))) throw new IOException("同目录中已有这个名称，请换一个。");
                Stem = box.Text; DialogResult = true;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException) { error.Text = ex.Message; }
        };
        buttons.Children.Add(cancel); buttons.Children.Add(accept); panel.Children.Add(buttons);
        Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }
}
