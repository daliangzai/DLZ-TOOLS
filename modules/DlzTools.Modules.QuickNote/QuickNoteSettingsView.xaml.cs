using System.Windows;
using System.Windows.Controls;

namespace DlzTools.Modules.QuickNote;

public partial class QuickNoteSettingsView : UserControl
{
    private readonly QuickNoteModule _module;

    public QuickNoteSettingsView(QuickNoteModule module)
    {
        _module = module;
        InitializeComponent();
        HotkeyStateText.Text = module.HotkeyAvailable ? "已生效" : "被其他程序占用，请用下方按钮打开";
    }

    private void OpenButton_Click(object sender, RoutedEventArgs e) => _module.OpenWindow();
}
