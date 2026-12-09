using System.ComponentModel;
using System.Windows;

namespace Processing.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 在工序引擎记录停止反馈后再关闭窗口。
        if (Workspace.RequestStopForClose())
            e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        LinuxCnc.Disconnect();
        base.OnClosed(e);
    }
}
