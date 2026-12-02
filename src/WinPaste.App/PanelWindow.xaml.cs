using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinPaste.Core;
using WinPaste.Data;
using WinPaste.Platform;

namespace WinPaste.App;

public partial class PanelWindow : Window
{
    private static readonly System.Windows.Media.Brush CardBg =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFA, 0xFA, 0xFB));

    private static readonly System.Windows.Media.Brush CardBorder =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xEA, 0xED));

    private static readonly System.Windows.Media.Brush TextMain =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1F, 0x23, 0x29));

    private static readonly System.Windows.Media.Brush TextMinor =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9C, 0xA3, 0xAF));

    private static readonly System.Windows.Media.Brush PinBar =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB));

    private static readonly System.Windows.Media.Brush TabActiveBg =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEE, 0xF3, 0xFE));

    private static readonly System.Windows.Media.Brush TabActiveFg =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x25, 0x63, 0xEB));

    private static readonly System.Windows.Media.Brush TabIdleFg =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6B, 0x72, 0x80));

    private DateTime _shownAt = DateTime.MinValue;
    private IReadOnlyList<ClipRecord> _clips = Array.Empty<ClipRecord>();
    private bool _showPinned;

    /// <summary>用户点了某张卡片，参数是那条记录。</summary>
    public event Action<ClipRecord>? CardActivated;

    public PanelWindow()
    {
        InitializeComponent();

        SearchBox.TextChanged += (_, _) =>
        {
            PlaceholderText.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ApplyFilter(SearchBox.Text);
        };

        HistoryTab.MouseLeftButtonUp += (_, _) => SwitchTab(false);
        PinnedTab.MouseLeftButtonUp += (_, _) => SwitchTab(true);

        // 点面板外自动收起。底部面板占掉四分之一屏，不能只靠 Esc 关。
        // 但要放过刚显示的那一瞬间：SetForegroundWindow 可能失败，会立刻触发 Deactivated。
        Deactivated += (_, _) =>
        {
            if (!IsVisible) return;
            if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 400) return;
            Hide();
        };

        UpdateTabStyles();
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public void MarkShown() => _shownAt = DateTime.UtcNow;

    /// <summary>每次唤起都从「干净状态」开始：清空搜索词，回到剪贴板页签。</summary>
    public void PrepareForShow()
    {
        SearchBox.Text = string.Empty;
        PlaceholderText.Visibility = Visibility.Visible;
        _showPinned = false;
        UpdateTabStyles();
        Render();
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

    public void SetClips(IReadOnlyList<ClipRecord> clips)
    {
        _clips = clips;
        Render();
    }

    private void SwitchTab(bool pinned)
    {
        if (_showPinned == pinned) return;
        _showPinned = pinned;
        UpdateTabStyles();
        Render();
        FocusSearch();
    }

    private void UpdateTabStyles()
    {
        HistoryTab.Background = _showPinned ? System.Windows.Media.Brushes.Transparent : TabActiveBg;
        HistoryTabText.Foreground = _showPinned ? TabIdleFg : TabActiveFg;
        HistoryTabText.FontWeight = _showPinned ? FontWeights.Normal : FontWeights.Medium;

        PinnedTab.Background = _showPinned ? TabActiveBg : System.Windows.Media.Brushes.Transparent;
        PinnedTabText.Foreground = _showPinned ? TabActiveFg : TabIdleFg;
        PinnedTabText.FontWeight = _showPinned ? FontWeights.Medium : FontWeights.Normal;
    }

    /// <summary>渲染当前页签。左键「剪贴板」= 历史，右键「固定」= 常驻条目。</summary>
    private void Render()
    {
        CardHost.Children.Clear();

        var items = _clips.Where(c => c.Pinned == _showPinned).ToList();

        if (items.Count == 0)
        {
            CardHost.Children.Add(BuildEmptyCard(
                _showPinned ? "还没有固定的内容。\n把常用片段点右键固定到这里" : "复制点什么试试"));
        }
        else
        {
            foreach (var clip in items)
                CardHost.Children.Add(BuildCard(clip));
        }

        ApplyFilter(SearchBox.Text);
    }

    /// <summary>按搜索词做不区分大小写的子串过滤，纯内存操作。</summary>
    private void ApplyFilter(string keyword)
    {
        var k = (keyword ?? "").Trim();

        foreach (var child in CardHost.Children.OfType<Border>())
        {
            if (child.Tag is not ClipRecord record)
            {
                child.Visibility = Visibility.Visible;
                continue;
            }

            var hit = k.Length == 0 ||
                      (record.Content?.Contains(k, StringComparison.OrdinalIgnoreCase) ?? false);
            child.Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private Border BuildCard(ClipRecord clip)
    {
        var text = new TextBlock
        {
            Text = clip.Preview,
            FontSize = 13,
            Foreground = TextMain,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 19,
            ClipToBounds = true
        };

        var time = new TextBlock
        {
            Text = RelativeTime(clip.UsedAt),
            FontSize = 11,
            Foreground = TextMinor,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var stack = new DockPanel();
        DockPanel.SetDock(time, Dock.Bottom);
        stack.Children.Add(time);
        stack.Children.Add(text);

        var content = new Grid();
        content.Children.Add(stack);

        if (clip.Pinned)
        {
            content.Children.Add(new Border
            {
                Height = 3,
                VerticalAlignment = VerticalAlignment.Top,
                Background = PinBar,
                CornerRadius = new CornerRadius(10, 10, 0, 0),
                Margin = new Thickness(-12, -10, -12, 0)
            });
        }

        var card = new Border
        {
            Width = 176,
            Margin = new Thickness(0, 0, 12, 0),
            Padding = new Thickness(12, 10, 12, 10),
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(10),
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            Child = content,
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = clip,
            ToolTip = clip.Preview.Length > 120 ? clip.Preview : null
        };

        card.MouseLeftButtonUp += (_, _) => CardActivated?.Invoke(clip);
        return card;
    }

    private static Border BuildEmptyCard(string hint) => new()
    {
        Width = 176,
        Margin = new Thickness(0, 0, 12, 0),
        VerticalAlignment = VerticalAlignment.Stretch,
        CornerRadius = new CornerRadius(10),
        Background = CardBg,
        BorderBrush = CardBorder,
        BorderThickness = new Thickness(1),
        Child = new TextBlock
        {
            Text = hint,
            FontSize = 12,
            Foreground = TextMinor,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 0)
        }
    };

    private static string RelativeTime(long unixMs)
    {
        var delta = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
        if (delta.TotalSeconds < 60) return "刚刚";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes} 分钟前";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours} 小时前";
        return $"{(int)delta.TotalDays} 天前";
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
