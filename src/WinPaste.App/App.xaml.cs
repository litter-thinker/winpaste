using System.IO;
using System.Windows;
using System.Windows.Interop;
using WinPaste.Core;
using WinPaste.Data;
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
    private ClipService? _clips;
    private IntPtr _hwnd;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            Log.Error("未处理异常", ex);
            WriteStartupError(ex?.ToString() ?? "未知异常");
        };

        try
        {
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
            StartClipboardCapture();

            Log.Info("初始化完成。");

            // 首次启动必须让用户看见东西。托盘程序静默启动，用户会以为它没打开。
            ShowPanel();
            _tray?.Notify("WinPaste 已启动", "按 Ctrl+Shift+V 随时打开面板；右键托盘图标可退出。");
        }
        catch (Exception ex)
        {
            Log.Error("启动失败", ex);
            WriteStartupError(ex.ToString());
            System.Windows.MessageBox.Show(
                "WinPaste 启动失败：\n\n" + ex.Message +
                "\n\n详细信息已写入程序目录下的 startup-error.log",
                "WinPaste 启动失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
        }
    }

    /// <summary>
    /// 启动阶段的异常可能发生在日志系统就绪之前，因此额外写一份到程序目录，保证可诊断。
    /// </summary>
    private static void WriteStartupError(string text)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "startup-error.log");
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}{text}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // 连这个都写不了就没办法了
        }
    }

    /// <summary>
    /// 预热：提前构造窗口并完成一次布局与渲染，保证首次按快捷键时不付首次创建的成本。
    /// </summary>
    private void CreatePanel()
    {
        _panel = new PanelWindow { Opacity = 0 };

        // 窗口一旦 Close 掉就再也 Show 不回来，热键也会失效。除退出流程外一律拦截。
        _panel.Closing += (_, args) =>
        {
            if (_isExiting) return;
            args.Cancel = true;
            _panel?.Hide();
        };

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

    /// <summary>接上剪贴板监听。消息驱动，不轮询。</summary>
    private void StartClipboardCapture()
    {
        _clips = new ClipService(AppPaths.DbPath);
        _clips.Changed += RefreshPanel;

        if (!NativeMethods.AddClipboardFormatListener(_hwnd))
        {
            Log.Error("注册剪贴板监听失败，复制的内容不会被收录。");
            return;
        }

        _panel!.CardActivated += OnCardActivated;
        RefreshPanel();
        Log.Info($"剪贴板监听已启动，已有 {_clips.Snapshot().Count} 条记录。");
    }

    /// <summary>可能在后台线程触发，必须切回 UI 线程。</summary>
    private void RefreshPanel()
    {
        if (Dispatcher.HasShutdownStarted) return;

        if (Dispatcher.CheckAccess())
        {
            _panel?.SetClips(_clips?.Snapshot() ?? Array.Empty<ClipRecord>());
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
                _panel?.SetClips(_clips?.Snapshot() ?? Array.Empty<ClipRecord>())));
        }
        catch (Exception ex)
        {
            Log.Error("刷新面板失败", ex);
        }
    }

    private void OnCardActivated(ClipRecord clip)
    {
        if (_clips is null) return;

        if (_clips.CopyToClipboard(clip))
        {
            Log.Info($"已复制到剪贴板: #{clip.Id} {clip.CharCount} 字");

            // 阶段 3 会在这里补上「自动 Ctrl+V 粘贴到前台窗口」
            HidePanel();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            TogglePanel();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            _clips?.OnClipboardChanged();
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
        if (_panel is null || Dispatcher.HasShutdownStarted) return;

        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            _panel.SetClips(_clips?.Snapshot() ?? Array.Empty<ClipRecord>());
            _panel.PrepareForShow();
            _panel.Opacity = 0;
            _panel.Show();
            _panel.DockToBottom();
            _panel.Activate();
            NativeMethods.SetForegroundWindow(_panel.Handle);
            _panel.Opacity = 1;
            _panel.FocusSearch();
            _panel.MarkShown();

            Log.Info($"面板显示耗时 {sw.Elapsed.TotalMilliseconds:F1} ms");
        }
        catch (InvalidOperationException ex)
        {
            // 窗口正在关闭时收到唤起请求，属竞态，忽略本次即可，不能让整个进程崩掉
            Log.Error("面板状态异常，已忽略本次唤起", ex);
        }
        catch (Exception ex)
        {
            Log.Error("显示面板失败", ex);
        }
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
                if (Dispatcher.HasShutdownStarted) break;

                try
                {
                    Dispatcher.BeginInvoke(new Action(ShowPanel));
                }
                catch (Exception ex)
                {
                    Log.Error("转交唤起请求失败，监听线程退出", ex);
                    break;
                }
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
        _isExiting = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;

        try
        {
            _hotkey?.Unregister();
            _hwndSource?.RemoveHook(WndProc);
            if (_hwnd != IntPtr.Zero) NativeMethods.RemoveClipboardFormatListener(_hwnd);
        }
        catch (Exception ex)
        {
            Log.Error("释放热键失败", ex);
        }

        _tray?.Dispose();
        _clips?.Dispose();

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
