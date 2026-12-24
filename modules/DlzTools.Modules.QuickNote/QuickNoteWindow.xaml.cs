using System.Windows;
using System.Windows.Controls;

namespace DlzTools.Modules.QuickNote;

public partial class QuickNoteWindow : Window
{
    private readonly Action<string> _onTextChanged;
    private bool _loading = true;

    public QuickNoteWindow(string initialText, Action<string> onTextChanged)
    {
        _onTextChanged = onTextChanged;
        InitializeComponent();
        Editor.Text = initialText ?? string.Empty;
        Editor.CaretIndex = Editor.Text.Length;
        _loading = false;
    }

    public string NoteText => Editor.Text;

    public void FocusEditor()
    {
        Editor.Focus();
        Editor.CaretIndex = Editor.Text.Length;
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _onTextChanged(Editor.Text);
    }
}
