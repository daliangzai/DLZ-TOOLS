using System.Windows;
using System.Windows.Controls;

namespace DlzTools.Modules.AudioMonitor;

public partial class AudioMonitorView : UserControl
{
    private readonly AudioMonitorModule _module;

    public AudioMonitorView(AudioMonitorModule module)
    {
        _module = module;
        InitializeComponent();
        DataContext = module;
    }

    private void ToggleButton_Click(object sender, RoutedEventArgs e) => _module.ToggleWindow();
}
