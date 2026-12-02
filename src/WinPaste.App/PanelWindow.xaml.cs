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

    private readonly List<(Border Card, ClipRecord Record)> _cards = new();
    private readonly List<Border> _visible = new();
    private int _selected = -1;
    private bool _inCards;

    /// <summary>用户确认了某张卡片。paste=true 表示粘到前台窗口，false 表示只写回剪贴板。</summary>
    public event Action<ClipRecord, bool>? CardActivated;

    /// <summary>用户要求把当前选中的卡片固定 / 取消固定。</summary>
    public event Action<ClipRecord>? PinToggled;

    /// <summary>用户删除了某张卡片（此时只是从界面移除，数据库由 App 延迟提交，可撤销）。</summary>
    public event Action<ClipRecord>? DeleteRequested;

    /// <summary>用户按 Ctrl+Z 撤销删除。</summary>
    public event Action? UndoRequested;

    /// <summary>用户要求写一条便签（Ctrl+N）。</summary>
    public event Action? NoteRequested;

    private readonly System.Windows.Threading.DispatcherTimer _toastTimer = new();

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

        HistoryTab.MouseLeftButtonUp += (_, e) => { e.Handled = true; SwitchTab(false); };
        PinnedTab.MouseLeftButtonUp += (_, e) => { e.Handled = true; SwitchTab(true); };

        // 点面板内空白处也收起。子元素（搜索框、页签、卡片）会把事件标记为已处理，
        // 所以这个处理器只会在真正的空白区域触发。
        RootGrid.MouseLeftButtonUp += (_, _) => Hide();

        // 面板打开时不抢焦点，所以要输入必须自己点搜索框
        SearchHost.MouseLeftButtonDown += (_, e) => e.Handled = true;
        SearchHost.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            FocusSearch();
        };

        HistoryTab.MouseLeftButtonDown += (_, e) => e.Handled = true;
        PinnedTab.MouseLeftButtonDown += (_, e) => e.Handled = true;

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };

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
        _cards.Clear();
        _visible.Clear();
        _inCards = false;

        var items = _clips.Where(c => c.Pinned == _showPinned).ToList();

        if (items.Count == 0)
        {
            CardHost.Children.Add(BuildEmptyCard(
                _showPinned ? "还没有固定的内容。\n在历史里选中一张卡片，按 Ctrl+P 固定" : "复制点什么试试"));
        }
        else
        {
            foreach (var clip in items)
            {
                var card = BuildCard(clip);
                _cards.Add((card, clip));
                CardHost.Children.Add(card);
            }
        }

        ApplyFilter(SearchBox.Text);
    }

    /// <summary>按搜索词做不区分大小写的子串过滤，纯内存操作。</summary>
    private void ApplyFilter(string keyword)
    {
        var k = (keyword ?? "").Trim();
        _visible.Clear();

        foreach (var (card, record) in _cards)
        {
            var hit = k.Length == 0 ||
                      (record.Content?.Contains(k, StringComparison.OrdinalIgnoreCase) ?? false);

            card.Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
            if (hit) _visible.Add(card);
        }

        _inCards = false;
        _selected = -1;
        UpdateSelectionVisual();
    }

    private void EnterCards(int index)
    {
        if (_visible.Count == 0) return;
        _inCards = true;
        _selected = Math.Clamp(index, 0, _visible.Count - 1);
        UpdateSelectionVisual();
    }

    private void MoveSelection(int delta)
    {
        if (_visible.Count == 0) return;
        _selected = Math.Clamp(_selected + delta, 0, _visible.Count - 1);
        UpdateSelectionVisual();
    }

    private void ExitCards()
    {
        _inCards = false;
        _selected = -1;
        UpdateSelectionVisual();
    }

    private void UpdateSelectionVisual()
    {
        for (var i = 0; i < _visible.Count; i++)
        {
            var card = _visible[i];
            var active = _inCards && i == _selected;
            card.BorderBrush = active ? PinBar : CardBorder;
            card.BorderThickness = new Thickness(active ? 2 : 1);
        }

        if (_inCards && _selected >= 0 && _selected < _visible.Count)
            _visible[_selected].BringIntoView();
    }

    private ClipRecord? SelectedRecord
    {
        get
        {
            if (!_inCards || _selected < 0 || _selected >= _visible.Count) return null;
            var card = _visible[_selected];
            return _cards.FirstOrDefault(c => c.Card == card).Record;
        }
    }

    private void TogglePinSelected()
    {
        var record = SelectedRecord;
        if (record is null) return;
        PinToggled?.Invoke(record);
    }

    /// <summary>
    /// 删除先从界面移除，数据库由 App 延迟 3 秒提交，期间可 Ctrl+Z 撤销。
    /// 直接删库就没法撤销了。
    /// </summary>
    private void DeleteSelected()
    {
        var record = SelectedRecord;
        if (record is null) return;

        var index = _selected;
        var entry = _cards.FirstOrDefault(c => c.Record.Id == record.Id);
        _cards.Remove(entry);
        CardHost.Children.Remove(entry.Card);
        _visible.Remove(entry.Card);

        if (_visible.Count == 0)
        {
            _inCards = false;
            _selected = -1;
        }
        else
        {
            _selected = Math.Clamp(index, 0, _visible.Count - 1);
        }

        UpdateSelectionVisual();
        ShowToast("已删除 · 3 秒内 Ctrl+Z 撤销", 3000);
        DeleteRequested?.Invoke(record);
    }

    public void ShowToast(string text, int milliseconds)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _toastTimer.Start();
    }

    public void HideToast()
    {
        _toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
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

        card.MouseLeftButtonDown += (_, e) => e.Handled = true;
        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            CardActivated?.Invoke(clip, true);
        };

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

        // 焦点始终在搜索框，所以方向键先在这里拦：搜索框里 ←→ 是移动光标，
        // 只有进入卡片行之后才改成「选卡片」。
        if (!_inCards && e.Key == System.Windows.Input.Key.Down)
        {
            EnterCards(0);
            e.Handled = true;
            return;
        }

        // 撤销删除要在任何时候都能按，不限于卡片行模式
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == System.Windows.Input.Key.Z)
            {
                UndoRequested?.Invoke();
                e.Handled = true;
                return;
            }

            if (e.Key == System.Windows.Input.Key.N)
            {
                Hide();
                NoteRequested?.Invoke();
                e.Handled = true;
                return;
            }
        }

        if (_inCards)
        {
            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (ctrl && e.Key == System.Windows.Input.Key.P)
            {
                TogglePinSelected();
                e.Handled = true;
                return;
            }

            // 只在卡片行模式接管 Delete，否则会抢掉搜索框的删字功能
            if (e.Key == System.Windows.Input.Key.Delete)
            {
                DeleteSelected();
                e.Handled = true;
                return;
            }

            switch (e.Key)
            {
                case System.Windows.Input.Key.Left:
                    MoveSelection(-1);
                    e.Handled = true;
                    return;
                case System.Windows.Input.Key.Right:
                    MoveSelection(1);
                    e.Handled = true;
                    return;
                case System.Windows.Input.Key.Up:
                    ExitCards();
                    e.Handled = true;
                    return;
                case System.Windows.Input.Key.Enter:
                {
                    var clip = SelectedRecord;
                    if (clip is not null)
                    {
                        var paste = (Keyboard.Modifiers & ModifierKeys.Control) == 0;
                        Hide();
                        CardActivated?.Invoke(clip, paste);
                    }
                    e.Handled = true;
                    return;
                }
            }
        }

        base.OnPreviewKeyDown(e);
    }
}
