using System.Windows;
using System.Windows.Input;

namespace WinPaste.App;

/// <summary>手写便签的小窗口。保存后自动固定，不参与容量淘汰。</summary>
public partial class NoteWindow : Window
{
    public string Result { get; private set; } = "";

    public NoteWindow()
    {
        InitializeComponent();

        SaveButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; Commit(); };
        CancelButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; Close(); };

        // 只在标题区拖动，避免 DragMove 吞掉按钮点击
        HeaderArea.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        Loaded += (_, _) => Editor.Focus();
    }

    private void Commit()
    {
        var text = Editor.Text.Trim();
        if (text.Length == 0)
        {
            Close();
            return;
        }

        Result = text;
        DialogResult = true;
        Close();
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        if (e.Key == System.Windows.Input.Key.Enter &&
            (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            Commit();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }
}
