using System.ComponentModel;
using System.Windows;
using DlzTools.Host.ViewModels;

namespace DlzTools.Host.Views;

public partial class MainWindow : Window
{
    private bool _trayHintShown;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 关闭按钮只隐藏到托盘；真正退出走托盘菜单或 Application.Shutdown
        if (!App.IsExiting)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                if (Application.Current is App app)
                    app.NotifyFromTray("DLZ-TOOLS 仍在后台运行", "双击托盘图标可重新打开；右键托盘图标选择「退出」可完全退出。");
            }
            return;
        }

        base.OnClosing(e);
    }
}
