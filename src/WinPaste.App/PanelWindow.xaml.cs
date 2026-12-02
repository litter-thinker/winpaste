using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WinPaste.Platform;

namespace WinPaste.App;

public partial class PanelWindow : Window
{
    public PanelWindow()
    {
        InitializeComponent();
        SearchBox.TextChanged += (_, _) =>
            PlaceholderText.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>每次唤起都从「干净状态」开始：清空搜索词，避免用户误以为内容丢了。</summary>
    public void PrepareForShow()
    {
        SearchBox.Text = string.Empty;
        PlaceholderText.Visibility = Visibility.Visible;
    }

    /// <summary>跟随当前焦点窗口定位。用 SetWindowPos 直接下物理像素，绕开 WPF 的 DIP 换算。</summary>
    public void PositionNearForeground()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!NativeMethods.GetWindowRect(hwnd, out var self)) return;

        var (x, y) = WindowPlacer.Place(self);
        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            x,
            y,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            Hide();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }
}
