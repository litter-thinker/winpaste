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
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF));

    private static readonly System.Windows.Media.Brush CardBorder =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEF, 0xF1, 0xF4));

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

    private static readonly System.Windows.Media.Brush SearchIdleBg =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF));

    private static readonly System.Windows.Media.Brush SearchIdleBorder =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE6, 0xE8, 0xEC));

    /// <summary>选中卡片的淡蓝底，给一点颜色但不抢内容。</summary>
    private static readonly System.Windows.Media.Brush SelectedBg =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF4, 0xF8, 0xFF));

    /// <summary>图片卡的标注色，和文字卡区分开。</summary>
    private static readonly System.Windows.Media.Brush AccentImage =
        new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x7C, 0x5C, 0xE0));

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

    /// <summary>用户要求打开预览（空格 / 右键菜单）。</summary>
    public event Action<ClipRecord>? PreviewRequested;

    private readonly System.Windows.Threading.DispatcherTimer _toastTimer = new();

    private bool _menuOpen;

    private bool _showNumbers;
    private readonly Dictionary<Border, TextBlock> _badges = new();

    /// <summary>
    /// 面板的三个停靠位，按「搜索 → 收藏夹 → 剪贴板」成环。
    /// Alt+F 往右转一格，Alt+D 往左转一格。
    /// </summary>
    private enum PanelStop
    {
        Search,
        Favorite,
        History
    }

    private static readonly PanelStop[] StopRing = { PanelStop.Search, PanelStop.Favorite, PanelStop.History };

    private PanelStop _stop = PanelStop.History;

    private double _scale = 1.0;
    private bool _dragging;
    private int _dragStartCursorY;
    private double _dragStartHeightPx;
    private double _dragBottomEdgeDip;
    private System.Windows.Media.Brush _cardBg = CardBg;

    /// <summary>用户拖完高度后触发，参数是占工作区高度的百分比。</summary>
    public event Action<double>? HeightRatioChanged;

    /// <summary>
    /// 右键菜单打开中。菜单是独立弹出的窗口，落点在面板矩形之外，
    /// 若不屏蔽全局点击钩子，点菜单项的瞬间面板就会被收起。
    /// </summary>
    public bool IsMenuOpen => _menuOpen;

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

        // 面板默认不抢焦点，所以要点搜索框时才临时允许激活
        SearchHost.MouseLeftButtonDown += (_, e) => e.Handled = true;
        SearchHost.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            EnterSearchMode();
        };

        HistoryTab.MouseLeftButtonDown += (_, e) => e.Handled = true;
        PinnedTab.MouseLeftButtonDown += (_, e) => e.Handled = true;

        // 卡片保持圆角正方形：宽度跟随可用高度，圆角按比例缩放
        CardHost.SizeChanged += (_, _) => UpdateCardSizes();

        // 顶部拖动条：改高度，底边保持不动
        ResizeHandle.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (!NativeMethods.GetCursorPos(out var cursor)) return;

            _dragging = true;
            _dragStartCursorY = cursor.Y;
            _dragStartHeightPx = Height * _scale;
            _dragBottomEdgeDip = Top + Height;
            ResizeHandle.CaptureMouse();
        };

        ResizeHandle.MouseMove += (_, e) =>
        {
            if (!_dragging) return;
            if (!NativeMethods.GetCursorPos(out var cursor)) return;

            var deltaPx = _dragStartCursorY - cursor.Y; // 往上拖为正
            var maxHeightPx = SystemParameters.WorkArea.Height * 0.85 * _scale;
            var wantedPx = Math.Clamp(_dragStartHeightPx + deltaPx, 180 * _scale, maxHeightPx);

            Height = wantedPx / _scale;
            Top = _dragBottomEdgeDip - Height;
        };

        ResizeHandle.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!_dragging) return;

            _dragging = false;
            ResizeHandle.ReleaseMouseCapture();

            var ratio = Height / SystemParameters.WorkArea.Height * 100;
            HeightRatioChanged?.Invoke(Math.Round(ratio, 1));
        };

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
            if (_menuOpen) return;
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
        // 每次唤起都从「不抢焦点」状态开始
        LockNoActivate();

        SearchBox.Text = string.Empty;
        PlaceholderText.Visibility = Visibility.Visible;
        _showPinned = false;
        _showNumbers = false;
        _stop = PanelStop.History;
        UpdateTabStyles();
        UpdateSearchHighlight();
        Render();

        Log.Info($"面板不抢焦点: {_noActivateConfirmed}");
    }

    /// <summary>
    /// 贴住屏幕底部，宽度占满，高度取工作区的 25%。
    /// 尺寸用 DIP 下发给 WPF，位置用物理像素下发给 SetWindowPos，绕开高 DPI 换算。
    /// </summary>
    public void DockToBottom(int heightPercent = 32)
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero) return;

        var (x, y, widthPx, heightPx) = WindowPlacer.BottomDock(heightPercent);

        var dpi = NativeMethods.GetDpiForWindow(hwnd);
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;
        _scale = scale;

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
        _stop = pinned ? PanelStop.Favorite : PanelStop.History;
        UpdateSearchHighlight();

        if (_showPinned == pinned) return;
        _showPinned = pinned;
        UpdateTabStyles();
        Render();

        // 鼠标点的页签（面板已激活）才把光标放进搜索框；
        // Alt+D 这种全局操作不能抢焦点，否则又把用户原来的输入位置顶掉。
        if (IsActive) FocusSearch();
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

    /// <summary>
    /// 开关毛玻璃。失败时自动退回纯白，绝不留下一个看不见的窗口。
    /// 玻璃模式下卡片改回纯白 —— 底与卡都半透明会糊成一片，文字对比度会掉。
    /// </summary>
    public bool SetGlass(bool enabled)
    {
        var handle = Handle;
        var ok = enabled && handle != IntPtr.Zero && GlassEffect.TryEnable(handle);

        PanelBorder.Background = ok
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF))
            : System.Windows.Media.Brushes.White;

        PanelBorder.BorderBrush = ok
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF))
            : CardBorder;

        _cardBg = ok
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))
            : CardBg;

        Render();
        return ok;
    }

    /// <summary>
    /// 让每张卡片变成圆角正方形：宽度 = 卡片行可用高度，圆角随之等比缩放。
    /// 面板高度被拖动时也会跟着重算，形状始终不变。
    /// </summary>
    private void UpdateCardSizes()
    {
        var side = CardHost.ActualHeight;
        if (side < 96) return;

        side -= 1;
        var radius = Math.Clamp(side * 0.12, 10, 26);

        foreach (var child in CardHost.Children.OfType<Border>())
        {
            child.Width = side;
            child.CornerRadius = new CornerRadius(radius);
        }
    }

    /// <summary>渲染当前页签。左键「剪贴板」= 历史，右键「固定」= 常驻条目。</summary>
    private void Render()
    {
        CardHost.Children.Clear();
        _cards.Clear();
        _visible.Clear();
        _badges.Clear();
        _inCards = false;

        var items = _clips.Where(c => c.Pinned == _showPinned).ToList();

        if (items.Count == 0)
        {
            CardHost.Children.Add(BuildEmptyCard(
                _showPinned
                    ? "收藏夹还是空的\n在历史里右键卡片，选「添加到收藏夹」"
                    : "还没有内容\n复制点什么试试\n\nAlt+V 唤起 · Alt+数字 快选"));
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
        UpdateCardSizes();
    }

    /// <summary>
    /// 搜索：空格分隔多个关键词，全部命中才算命中（AND），不区分大小写。
    /// 纯内存操作，200 条以内无感。
    /// </summary>
    private void ApplyFilter(string keyword)
    {
        var terms = (keyword ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        _visible.Clear();

        foreach (var (card, record) in _cards)
        {
            var text = record.Content ?? "";
            var hit = terms.Length == 0 ||
                      terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

            card.Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
            if (hit) _visible.Add(card);
        }

        _inCards = _visible.Count > 0;
        _selected = _visible.Count > 0 ? 0 : -1;
        UpdateSelectionVisual();
        RenumberBadges();
    }

    /// <summary>打开面板时直接选中第一张，便于马上用 ←→ 挑、回车确认。</summary>
    public void SelectFirst() => EnterCards(0);

    /// <summary>Alt+F：往右转一格。</summary>
    public void CycleForward() => CycleStop(1);

    /// <summary>Alt+D：往左转一格。</summary>
    public void CycleBackward() => CycleStop(-1);

    private void CycleStop(int direction)
    {
        var index = Array.IndexOf(StopRing, _stop);
        if (index < 0) index = StopRing.Length - 1;

        var next = (index + direction + StopRing.Length) % StopRing.Length;
        ApplyStop(StopRing[next]);
    }

    /// <summary>搜索框在「搜索位」时高亮，让用户知道当前轮转到哪儿了。</summary>
    private void UpdateSearchHighlight()
    {
        var active = _stop == PanelStop.Search;

        SearchHost.Background = active ? TabActiveBg : SearchIdleBg;
        SearchHost.BorderBrush = active ? TabActiveFg : SearchIdleBorder;
        SearchHost.BorderThickness = new Thickness(active ? 2 : 1);
    }

    private void ApplyStop(PanelStop stop)
    {
        _stop = stop;
        HideNumbers();
        UpdateSearchHighlight();

        switch (stop)
        {
            case PanelStop.Search:
                if (_showPinned) { _showPinned = false; UpdateTabStyles(); Render(); }
                EnterSearchMode();
                break;

            case PanelStop.Favorite:
                if (!_showPinned) { _showPinned = true; UpdateTabStyles(); Render(); }
                SelectFirst();
                ReleaseSearchFocus();
                break;

            case PanelStop.History:
                if (_showPinned) { _showPinned = false; UpdateTabStyles(); Render(); }
                SelectFirst();
                ReleaseSearchFocus();
                break;
        }

        Log.Info($"面板位置: {stop}");
    }

    /// <summary>
    /// 从搜索位转到卡片位时，把光标从搜索框上摘下来。
    /// 否则方向键会被输入框吃掉，卡片选不动。
    /// </summary>
    private void ReleaseSearchFocus()
    {
        if (!IsActive) return;
        Keyboard.Focus(RootGrid);
    }

    /// <summary>
    /// 锁定「永不抢焦点」。面板默认就是这个状态：
    /// 点卡片、点页签都不会把焦点从用户正在输入的框里夺走，
    /// 粘贴时前台窗口的输入焦点原封不动，Ctrl+V 才能落到正确的控件上。
    /// </summary>
    public void LockNoActivate()
    {
        NativeMethods.SetNoActivate(Handle, true);

        var style = NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_EXSTYLE);
        _noActivateConfirmed = (style & NativeMethods.WS_EX_NOACTIVATE) != 0;
    }

    private bool _noActivateConfirmed;

    /// <summary>Alt+F：面板取得焦点并把光标放进搜索框。</summary>
    public void EnterSearchMode()
    {
        HideNumbers();

        // 搜索必须能打字，只能临时允许激活
        NativeMethods.SetNoActivate(Handle, false);

        if (!IsActive) Activate();

        Dispatcher.BeginInvoke(new Action(FocusSearch),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void EnterCards(int index)
    {
        if (_visible.Count == 0) return;
        _inCards = true;
        _selected = Math.Clamp(index, 0, _visible.Count - 1);
        UpdateSelectionVisual();
    }

    public void MoveSelection(int delta)
    {
        if (_visible.Count == 0) return;

        if (!_inCards)
        {
            EnterCards(0);
            return;
        }

        _selected = Math.Clamp(_selected + delta, 0, _visible.Count - 1);
        UpdateSelectionVisual();
    }

    /// <summary>Home / End：跳到第一张或最后一张。</summary>
    public void JumpSelection(bool toEnd)
    {
        if (_visible.Count == 0) return;
        EnterCards(toEnd ? _visible.Count - 1 : 0);
    }

    /// <summary>回车确认：粘贴当前选中的卡片。</summary>
    public bool ActivateSelected()
    {
        var clip = SelectedRecord;
        if (clip is null) return false;

        Hide();
        CardActivated?.Invoke(clip, true);
        return true;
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
            card.Background = active ? SelectedBg : _cardBg;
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

    /// <summary>空格：打开选中卡片的预览。</summary>
    public bool PreviewSelected()
    {
        var clip = SelectedRecord;
        if (clip is null) return false;

        PreviewRequested?.Invoke(clip);
        return true;
    }

    public bool NumbersVisible => _showNumbers;

    /// <summary>按住 Alt 时显示序号；对应当前页签里从左到右的顺序。</summary>
    public void ShowNumbers()
    {
        if (_showNumbers) return;
        _showNumbers = true;
        RenumberBadges();
    }

    public void HideNumbers()
    {
        if (!_showNumbers) return;
        _showNumbers = false;
        RenumberBadges();
    }

    /// <summary>Alt+数字：按当前可见顺序直接粘贴第 N 张。</summary>
    public bool PasteByIndex(int index)
    {
        if (index < 0 || index >= _visible.Count) return false;

        var entry = _cards.FirstOrDefault(c => c.Card == _visible[index]);
        if (entry.Record is null) return false;

        HideNumbers();
        CardActivated?.Invoke(entry.Record, true);
        return true;
    }

    private void RenumberBadges()
    {
        for (var i = 0; i < _visible.Count; i++)
        {
            if (!_badges.TryGetValue(_visible[i], out var text)) continue;

            text.Text = (i + 1).ToString();
            if (text.Parent is Border badge)
                badge.Visibility = _showNumbers ? Visibility.Visible : Visibility.Collapsed;
        }

        foreach (var (card, text) in _badges)
        {
            if (_visible.Contains(card)) continue;
            if (text.Parent is Border badge) badge.Visibility = Visibility.Collapsed;
        }
    }

    private Border BuildCard(ClipRecord clip)
    {
        var isImage = clip.Kind == "image";

        FrameworkElement body;

        if (isImage)
        {
            var thumb = ImageStore.Load(clip.ThumbPath, 360);

            body = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = CardBorder,
                ClipToBounds = true,
                Child = thumb is null
                    ? new TextBlock
                    {
                        Text = "图片已丢失",
                        FontSize = 11,
                        Foreground = TextMinor,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                    : new System.Windows.Controls.Image { Source = thumb, Stretch = Stretch.UniformToFill }
            };
        }
        else
        {
            body = new TextBlock
            {
                Text = clip.Preview,
                FontSize = 13,
                Foreground = TextMain,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 19,
                ClipToBounds = true
            };
        }

        var time = new TextBlock
        {
            Text = isImage ? $"图片 {clip.Content}" : RelativeTime(clip.UsedAt),
            FontSize = 11,
            Foreground = isImage ? AccentImage : TextMinor,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var stack = new DockPanel();
        DockPanel.SetDock(time, Dock.Bottom);
        stack.Children.Add(time);
        stack.Children.Add(body);

        var content = new Grid();
        content.Children.Add(stack);

        var badgeText = new TextBlock
        {
            Text = "",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = System.Windows.Media.Brushes.White,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var badge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = PinBar,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -4, -4, 0),
            Visibility = Visibility.Collapsed,
            Child = badgeText,
            IsHitTestVisible = false
        };

        content.Children.Add(badge);

        var card = new Border
        {
            Width = 176,
            Margin = new Thickness(0, 0, 12, 0),
            Padding = new Thickness(12, 10, 12, 10),
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(14),
            Background = _cardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            Child = content,
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = clip,
            ToolTip = clip.Preview.Length > 120 ? clip.Preview : null
        };

        _badges[card] = badgeText;

        // 卡片自带柔和投影，从玻璃底板上「浮」起来
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 14,
            ShadowDepth = 3,
            Direction = 270,
            Opacity = 0.10,
            Color = System.Windows.Media.Color.FromRgb(0x0F, 0x17, 0x28)
        };

        card.MouseLeftButtonDown += (_, e) => e.Handled = true;
        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            CardActivated?.Invoke(clip, true);
        };

        card.ContextMenu = BuildCardMenu(clip);
        return card;
    }

    /// <summary>
    /// 右键菜单：固定 / 删除。比 Ctrl+P 更容易被发现——键盘操作要求面板先有焦点，
    /// 而面板默认不抢焦点，所以右键是更顺手的入口。
    /// </summary>
    private ContextMenu BuildCardMenu(ClipRecord clip)
    {
        var menu = new ContextMenu
        {
            FontSize = 13,
            Padding = new Thickness(4)
        };

        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;

        var previewItem = new MenuItem
        {
            Header = "打开预览",
            Padding = new Thickness(10, 6, 24, 6)
        };
        previewItem.Click += (_, _) => PreviewRequested?.Invoke(clip);
        menu.Items.Add(previewItem);

        var pinItem = new MenuItem
        {
            Header = clip.Pinned ? "取消收藏" : "添加到收藏夹",
            Padding = new Thickness(10, 6, 24, 6)
        };
        pinItem.Click += (_, _) => PinToggled?.Invoke(clip);
        menu.Items.Add(pinItem);

        var deleteItem = new MenuItem
        {
            Header = "删除",
            Padding = new Thickness(10, 6, 24, 6)
        };
        deleteItem.Click += (_, _) => DeleteByRecord(clip);
        menu.Items.Add(deleteItem);

        return menu;
    }

    /// <summary>右键删除：先把这条设为选中，再走统一的删除流程（保留 3 秒撤销）。</summary>
    private void DeleteByRecord(ClipRecord clip)
    {
        for (var i = 0; i < _visible.Count; i++)
        {
            var entry = _cards.FirstOrDefault(c => c.Card == _visible[i]);
            if (entry.Record is null || entry.Record.Id != clip.Id) continue;

            _inCards = true;
            _selected = i;
            DeleteSelected();
            return;
        }
    }

    private Border BuildEmptyCard(string hint) => new()
    {
        Width = 176,
        Margin = new Thickness(0, 0, 12, 0),
        VerticalAlignment = VerticalAlignment.Stretch,
        CornerRadius = new CornerRadius(14),
        Background = _cardBg,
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
                case System.Windows.Input.Key.Space:
                {
                    // 焦点在搜索框时空格是打字，不能抢
                    if (Keyboard.FocusedElement == SearchBox) break;

                    PreviewSelected();
                    e.Handled = true;
                    return;
                }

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
