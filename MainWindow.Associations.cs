using System.Windows;

namespace Qinglan;

public partial class MainWindow
{
    private void Associations_Click(object sender, RoutedEventArgs e)
    {
        if (_fileOperationBusy) { ShowToast("正在处理文件，请稍候。"); return; }
        try { new AssociationDialog(this).ShowDialog(); }
        catch (Exception ex) { ShowToast("无法打开格式关联选项：" + ex.Message); }
    }
}
