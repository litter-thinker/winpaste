using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinPaste.Core;
using WinPaste.Platform;

namespace WinPaste.App;

public partial class PanelWindow : Window
{
    private DateTime _shownAt = DateTime.MinValue;

    public PanelWindow()
    {
        InitializeComponent();

        SearchBox.TextChanged += (_, _) =>
            PlaceholderText.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;

        // 点面板外自动收起。底部面板占掉四分之一屏，不能只靠 Esc 关。
        // 但要放过刚显示的那一瞬间：SetForegroundWindow 可能失败，会立刻触发 Deactivated。
        Deactivated += (_, _) =>
        {
            if (!IsVisible) return;
            if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 400) return;
            Hide();
        };

        BuildPlaceholderCards();
    }

    public void MarkShown() => _shownAt = DateTime.UtcNow;

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>每次唤起都从「干净状态」开始：清空搜索词，避免用户误以为内容丢了。</summary>
    public void PrepareForShow()
    {
        SearchBox.Text = string.Empty;
        PlaceholderText.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 贴住屏幕底部，宽度占满，高度取工作区的 25%。
    /// 尺寸用 DIP 下发给 WPF，位置用物理像素下发给 SetWindowPos，绕开高 DPI 换算。
    /// </summary>
    public void DockToBottom()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero) return;

        var (x, y, widthPx, heightPx) = WindowPlacer.BottomDock();

        var dpi = NativeMethods.GetDpiForWindow(hwnd);
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;

        Width = widthPx / scale;
        Height = heightPx / scale;

        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            x,
            y,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

        Log.Info($"底部停靠: ({x},{y}) {widthPx}×{heightPx} 缩放 {scale:F2}");
    }

    /// <summary>
    /// 阶段 1 还没有数据，先用空白卡片把「横向卡片架」的形状摆出来，
    /// 便于需求方确认布局，而不是对着一片空白想象。
    /// </summary>
    private void BuildPlaceholderCards()
    {
        // 铺满一行，且高度撑满可用空间，避免宽屏上显得空。
        for (var i = 0; i < 12; i++)
        {
            var card = new Border
            {
                Width = 176,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFA, 0xFA, 0xFB)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xEA, 0xED)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "等待复制",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC4, 0xC8, 0xCE)),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            CardHost.Children.Add(card);
        }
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
