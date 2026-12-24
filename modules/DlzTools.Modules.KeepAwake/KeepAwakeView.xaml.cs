using System.Windows;
using System.Windows.Controls;

namespace DlzTools.Modules.KeepAwake;

public partial class KeepAwakeView : UserControl
{
    private readonly KeepAwakeModule _module;

    public KeepAwakeView(KeepAwakeModule module)
    {
        _module = module;
        InitializeComponent();
        DataContext = module;
        HotkeyStateText.Text = module.HotkeyAvailable ? "已生效" : "被其他程序占用";
    }

    private void ToggleButton_Click(object sender, RoutedEventArgs e)
        => _module.IsActive = !_module.IsActive;
}
