using System.Windows;
using System.Windows.Interop;
using WinPaste.Core;
using WinPaste.Platform;

namespace WinPaste.App;

public partial class App : System.Windows.Application
{
    private const int HotkeyId = 0x5750;
    private const string MutexName = @"Local\WinPaste.SingleInstance";
    private const string ShowEventName = @"Local\WinPaste.ShowPanel";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private PanelWindow? _panel;
    private TrayController? _tray;
    private HotkeyManager? _hotkey;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppPaths.Ensure();
        Log.Init(AppPaths.LogsDir);

        _mutex = new Mutex(true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            Log.Info("已有实例在运行，通知其显示面板后退出。");
            SignalExistingInstance();
            Shutdown();
            return;
        }

        StartShowListener();
        CreatePanel();
        CreateTray();
        RegisterHotkey();

        Log.Info("初始化完成。");
    }

    /// <summary>
    /// 预热：提前构造窗口并完成一次布局与渲染，保证首次按快捷键时不付首次创建的成本。
    /// </summary>
    private void CreatePanel()
    {
        _panel = new PanelWindow { Opacity = 0 };
        _panel.Show();
        _panel.Hide();
        _panel.Opacity = 1;
        _hwnd = _panel.Handle;
        Log.Info($"面板已预热，句柄 0x{_hwnd.ToInt64():X}。");
    }

    private void CreateTray()
    {
        _tray = new TrayController(ShowPanel, ExitApplication);
    }

    private void RegisterHotkey()
    {
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        _hotkey = new HotkeyManager(_hwnd, HotkeyId);
        if (_hotkey.RegisterDefault())
        {
            Log.Info("全局热键 Ctrl+Shift+V 注册成功。");
            return;
        }

        Log.Error("全局热键 Ctrl+Shift+V 注册失败，可能被其他程序占用。");
        System.Windows.MessageBox.Show(
            "快捷键 Ctrl+Shift+V 已被其他程序占用。\n\n" +
            "WinPaste 仍在托盘中运行，可以从托盘图标打开面板。\n" +
            "快捷键修改将在后续版本提供。",
            "WinPaste",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            TogglePanel();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void TogglePanel()
    {
        if (_panel is null) return;
        if (_panel.IsVisible) HidePanel();
        else ShowPanel();
    }

    private void ShowPanel()
    {
        if (_panel is null) return;

        var sw = System.Diagnostics.Stopwatch.StartNew();

        _panel.PrepareForShow();
        _panel.Opacity = 0;
        _panel.Show();
        _panel.PositionNearForeground();
        _panel.Activate();
        NativeMethods.SetForegroundWindow(_panel.Handle);
        _panel.Opacity = 1;
        _panel.FocusSearch();

        Log.Info($"面板显示耗时 {sw.Elapsed.TotalMilliseconds:F1} ms");
    }

    private void HidePanel()
    {
        _panel?.Hide();
    }

    private void StartShowListener()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        var listener = new Thread(() =>
        {
            while (_showEvent.WaitOne())
            {
                Dispatcher.BeginInvoke(new Action(ShowPanel));
            }
        })
        {
            IsBackground = true,
            Name = "WinPaste.ShowListener"
        };

        listener.Start();
    }

    private static void SignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var handle))
            {
                handle.Set();
                handle.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error("通知已有实例失败", ex);
        }
    }

    private void ExitApplication()
    {
        Log.Info("用户从托盘要求退出。");
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _hotkey?.Unregister();
            _hwndSource?.RemoveHook(WndProc);
        }
        catch (Exception ex)
        {
            Log.Error("释放热键失败", ex);
        }

        _tray?.Dispose();

        try
        {
            _mutex?.ReleaseMutex();
        }
        catch
        {
            // 未持有时抛出，忽略
        }

        _mutex?.Dispose();
        Log.Info("WinPaste 已退出。");

        base.OnExit(e);
    }
}
