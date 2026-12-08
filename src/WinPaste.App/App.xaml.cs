using System.IO;
using System.Windows;
using System.Windows.Interop;
using WinPaste.Core;
using WinPaste.Data;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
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
    private HwndSource? _messageSource;
    private IntPtr _panelHwnd;
    private ClipService? _clips;
    private MouseClickWatcher? _mouseWatcher;
    private KeyboardWatcher? _keyboardWatcher;
    private IntPtr _savedFocus;
    private AppSettings _settings = new();
    private HotkeyPreset _currentPreset = HotkeyPresets.Default;
    private IntPtr _targetHwnd;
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

            // 任何未处理异常都落日志，避免"闪退且没有任何线索"
            DispatcherUnhandledException += (_, args) =>
            {
                Log.Error("界面线程未处理异常", args.Exception);
                args.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Log.Error("进程级未处理异常", args.ExceptionObject as Exception);

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Error("未观察的任务异常", args.Exception);
                args.SetObserved();
            };
            _settings = AppSettings.Load(AppPaths.SettingsPath);

            // 匿名设备标识：首次运行生成一次，之后一直沿用。与个人身份无关。
            if (string.IsNullOrWhiteSpace(_settings.DeviceId))
            {
                _settings.DeviceId = Guid.NewGuid().ToString("D");
                _settings.Save(AppPaths.SettingsPath);
            }

            Telemetry.DeviceId = _settings.DeviceId;
            Telemetry.Enabled = _settings.TelemetryEnabled;

            // 诊断/构建用：生成应用图标（多尺寸 PNG 打包成 ICO）。
            // 用法：WinPaste.exe --make-icon <输出路径>
            if (e.Args.Contains("--make-icon"))
            {
                var index = Array.IndexOf(e.Args, "--make-icon");
                var output = index + 1 < e.Args.Length
                    ? e.Args[index + 1]
                    : System.IO.Path.Combine(AppContext.BaseDirectory, "winpaste.ico");

                try
                {
                    IconGenerator.Write(output);
                    Log.Info($"图标已生成: {output}");
                }
                catch (Exception ex)
                {
                    Log.Error("生成图标失败", ex);
                }

                Shutdown();
                return;
            }

            // 诊断用：验证「弹窗抢焦点后再收起，目标窗口的输入焦点是否恢复」。
            // 用法：WinPaste.exe --selftest-focus
            if (e.Args.Contains("--selftest-focus"))
            {
                RunFocusSelfTest();
                Shutdown();
                return;
            }

            // 诊断用：往剪贴板放一张测试图，验证图片收录链路。
            // 用法：先让主程序跑着，再运行 WinPaste.exe --selftest-image
            if (e.Args.Contains("--selftest-image"))
            {
                try
                {
                    var width = 320;
                    var height = 200;
                    var bitmap = new System.Windows.Media.Imaging.WriteableBitmap(
                        width, height, 96, 96,
                        System.Windows.Media.PixelFormats.Bgra32, null);

                    var pixels = new byte[width * height * 4];
                    for (var i = 0; i < pixels.Length; i += 4)
                    {
                        pixels[i] = 0x40;     // B
                        pixels[i + 1] = 0x88; // G
                        pixels[i + 2] = 0xE0; // R
                        pixels[i + 3] = 0xFF; // A
                    }

                    bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), pixels, width * 4, 0);
                    bitmap.Freeze();

                    System.Windows.Clipboard.SetImage(bitmap);
                    Log.Info($"自检: 已把 {width}×{height} 测试图放入剪贴板");
                }
                catch (Exception ex)
                {
                    Log.Error("自检: 放置测试图失败", ex);
                }

                Shutdown();
                return;
            }

            // 诊断用：验证 SendInput 能否把 Ctrl+V 送进当前前台窗口。
            // 用法：先把焦点放到记事本，再运行 WinPaste.exe --selftest-paste
            if (e.Args.Contains("--selftest-paste"))
            {
                Log.Info("自检: 3 秒后向前台窗口发送 Ctrl+V");
                Task.Delay(3000).ContinueWith(_ =>
                {
                    var ok = NativeMethods.SendPasteInput();
                    Log.Info($"自检: SendInput 返回 {ok}");
                });

                var timer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(6)
                };
                timer.Tick += (_, _) => { timer.Stop(); Shutdown(); };
                timer.Start();
                return;
            }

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
            CreateMessageWindow();
            StartOutsideClickWatcher();
            StartKeyboardWatcher();
            CreateTray();
            RegisterHotkey();
            StartClipboardCapture();
            SyncAutoStart();

            var glass = _panel.SetGlass(_settings.GlassEffect);
            Log.Info($"毛玻璃效果: {(_settings.GlassEffect ? (glass ? "已启用" : "启用失败，回退纯白") : "关闭")}");

            Log.Info("初始化完成。");

            // 首次运行告知一次：收集什么、怎么关掉
            if (!_settings.PrivacyNoticeShown)
            {
                _settings.PrivacyNoticeShown = true;
                _settings.Save(AppPaths.SettingsPath);

                _tray?.Notify("WinPaste 已就绪",
                    "按 Alt+V 唤起面板。\n" +
                    "我们只收集匿名设备标识与版本号用于统计，不含任何剪贴板内容；" +
                    "可在托盘菜单关闭。",
                    8000);
            }

            Telemetry.Ping("start");

            // 首次启动必须让用户看见东西。托盘程序静默启动，用户会以为它没打开。
            ShowPanel();
            _tray?.Notify("WinPaste 已启动", $"按 {_currentPreset.Display} 随时打开面板；右键托盘图标可换快捷键或退出。");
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
        _panelHwnd = _panel.Handle;
        Log.Info($"面板已预热，句柄 0x{_panelHwnd.ToInt64():X}。");
    }

    /// <summary>
    /// 建一个只收消息、不显示的窗口，专门承载热键与剪贴板监听。
    /// 这样面板窗口将来重建（换主题、换布局）也不会把热键弄丢。
    /// </summary>
    private void CreateMessageWindow()
    {
        var parameters = new HwndSourceParameters("WinPasteMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };

        // HWND_MESSAGE = -3，只收消息的窗口
        parameters.ParentWindow = (IntPtr)(-3);

        _messageSource = new HwndSource(parameters);
        _messageSource.AddHook(WndProc);
        _hwnd = _messageSource.Handle;

        Log.Info($"消息窗口已创建，句柄 0x{_hwnd.ToInt64():X}。");
    }

    private void CreateTray()
    {
        _currentPreset = HotkeyPresets.Get(_settings.HotkeyId);

        _tray = new TrayController(
            ShowPanel,
            OpenNoteWindow,
            ExitApplication,
            HotkeyPresets.All,
            _currentPreset.Id,
            ApplyHotkey,
            OnPauseToggled,
            _settings.AutoStart,
            OnAutoStartToggled,
            _settings.GlassEffect,
            OnGlassToggled,
            _settings.TelemetryEnabled,
            OnTelemetryToggled,
            OnCheckUpdate,
            OnFeedback);
    }

    private void RegisterHotkey()
    {
        // 热键挂在消息窗口上，与面板窗口解耦
        _hotkey = new HotkeyManager(_hwnd, HotkeyId);

        // 用户选的键可能被别的程序占了，依次回退，确保总有一个能用。
        var candidates = new List<HotkeyPreset> { _currentPreset };
        candidates.AddRange(HotkeyPresets.All.Where(p => p.Id != _currentPreset.Id));

        foreach (var preset in candidates)
        {
            if (!_hotkey.Register(preset.Modifiers | NativeMethods.MOD_NOREPEAT, preset.VirtualKey))
                continue;

            if (preset.Id != _currentPreset.Id)
            {
                Log.Error($"快捷键 {_currentPreset.Display} 被占用，回退到 {preset.Display}。");
                _currentPreset = preset;
                _settings.HotkeyId = preset.Id;
                _settings.Save(AppPaths.SettingsPath);
                _tray?.UpdateHotkeyChecks(preset.Id);
            }

            Log.Info($"全局热键 {_currentPreset.Display} 注册成功。");
            return;
        }

        Log.Error("所有候选快捷键都注册失败。");
        System.Windows.MessageBox.Show(
            "所有候选快捷键都被其他程序占用，WinPaste 无法通过键盘唤起。\n\n" +
            "仍可从托盘图标打开面板，并在托盘右键菜单里换一个快捷键。",
            "WinPaste",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    /// <summary>从托盘菜单切换快捷键。失败则回滚到原来的键，不给用户留一个按了没反应的设置。</summary>
    private void ApplyHotkey(string id)
    {
        if (_hotkey is null) return;

        var previous = _currentPreset;
        var preset = HotkeyPresets.Get(id);
        if (preset.Id == previous.Id) return;

        if (!_hotkey.Register(preset.Modifiers | NativeMethods.MOD_NOREPEAT, preset.VirtualKey))
        {
            Log.Error($"快捷键 {preset.Display} 注册失败，回滚到 {previous.Display}。");
            _hotkey.Register(previous.Modifiers | NativeMethods.MOD_NOREPEAT, previous.VirtualKey);
            _tray?.UpdateHotkeyChecks(previous.Id);
            _tray?.Notify("切换失败", $"{preset.Display} 已被其他程序占用，仍使用 {previous.Display}。");
            return;
        }

        _currentPreset = preset;
        _settings.HotkeyId = preset.Id;
        _settings.Save(AppPaths.SettingsPath);
        _tray?.UpdateHotkeyChecks(preset.Id);

        Log.Info($"快捷键已改为 {preset.Display}");
        _tray?.Notify("快捷键已更改", $"现在按 {preset.Display} 打开面板。");
    }

    private void OnPauseToggled(bool paused)
    {
        if (_clips is not null) _clips.Paused = paused;
        Log.Info(paused ? "已暂停收录" : "已恢复收录");

        if (paused) HidePanel();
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
        _panel.PinToggled += OnPinToggled;
        _panel.DeleteRequested += OnDeleteRequested;
        _panel.UndoRequested += OnUndoDelete;
        _panel.NoteRequested += OpenNoteWindow;
        _panel.PreviewRequested += OnPreviewRequested;
        _panel.HeightRatioChanged += OnPanelHeightChanged;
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

    private void OnCardActivated(ClipRecord clip, bool paste)
    {
        if (_clips is null) return;
        if (!_clips.CopyToClipboard(clip)) return;

        var target = _targetHwnd;

        if (!paste || !_settings.PasteOnEnter || target == IntPtr.Zero || !NativeMethods.IsWindow(target))
        {
            HidePanel();
            return;
        }

        Log.Info($"回填 #{clip.Id}（{clip.CharCount} 字），目标窗口 0x{target.ToInt64():X}");

        Task.Run(() =>
        {
            try
            {
                // ① Alt 还按着时发出去的是 Ctrl+Alt+V，程序不认，必须等松手
                for (var i = 0; i < 100 && KeyboardWatcher.IsAltPhysicallyDown(); i++)
                    Thread.Sleep(10);

                // ② 先收面板，让 Windows 自己把前台还给上一个窗口。
                //    关键区别：系统恢复激活时会一并恢复目标窗口内部的焦点控件（比如搜索框里的光标），
                //    而程序调 SetForegroundWindow 只把窗口拉到前台，控件焦点不一定回来 ——
                //    那样 Ctrl+V 发出去了也没人接收，表现就是「粘不上」。
                Dispatcher.Invoke(new Action(HidePanel));
                Thread.Sleep(80);

                // ③ 万一前台没回到目标窗口，用 Alt+Tab 那种切换方式再抢一次
                if (NativeMethods.GetForegroundWindow() != target)
                {
                    NativeMethods.SwitchToThisWindow(target, true);
                    Thread.Sleep(120);
                    Log.Info($"切换后前台 0x{NativeMethods.GetForegroundWindow().ToInt64():X}");
                }

                // ④ 诊断：目标窗口里到底是谁拿着键盘焦点
                var focus = NativeMethods.GetFocusedControl(target);
                Log.Info($"目标线程焦点控件 0x{focus.Focus.ToInt64():X} 类名=[{focus.ClassName}]");

                // ⑤ 把唤起时记下的那个控件焦点还回去。
                //    面板抢过焦点后，某些程序（比如资源管理器的搜索框）不会自动恢复控件焦点，
                //    Ctrl+V 就到了窗口但没人接收。这里显式还原。
                if (_savedFocus != IntPtr.Zero && focus.Focus != _savedFocus)
                {
                    var restoredFocus = NativeMethods.RestoreFocus(target, _savedFocus);
                    Log.Info(restoredFocus ? "控件焦点已还原" : "控件焦点还原失败");
                    Thread.Sleep(40);
                }

                // ⑤ 注入前再确认一次前台真的是目标窗口，不是就再抢一次
                var foregroundNow = NativeMethods.GetForegroundWindow();
                if (foregroundNow != target)
                {
                    Log.Error($"注入前前台不符: 期望 0x{target.ToInt64():X} 实际 0x{foregroundNow.ToInt64():X}");
                    NativeMethods.ForceForeground(target);
                    Thread.Sleep(60);
                }

                // ⑥ 补一次 Ctrl+V（用 SendInput 带扫描码，keybd_event 会被部分程序丢弃）
                var ok = NativeMethods.SendPasteInput();
                Log.Info(ok
                    ? $"已发送 Ctrl+V，前台 0x{NativeMethods.GetForegroundWindow().ToInt64():X}"
                    : "Ctrl+V 注入被拒绝，可能目标程序权限更高");
            }
            catch (Exception ex)
            {
                Log.Error("自动粘贴失败", ex);
            }
        });
    }

    /// <summary>
    /// 焦点恢复自检：记事本在前台 → 弹一个会激活的窗口 → 收起 → 看记事本的输入焦点还在不在。
    /// 这决定了「点卡片后粘贴不上」到底是前台问题还是控件焦点问题。
    /// </summary>
    private static void RunFocusSelfTest()
    {
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wp_focus_test.txt");
        System.IO.File.WriteAllText(temp, "");

        var proc = System.Diagnostics.Process.Start("notepad.exe", $"\"{temp}\"");
        Thread.Sleep(2000);

        var target = NativeMethods.GetForegroundWindow();
        var before = NativeMethods.GetFocusedControl(target);

        var probe = new Window
        {
            Width = 240,
            Height = 120,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Topmost = true,
            Content = new System.Windows.Controls.TextBlock { Text = "probe" }
        };

        probe.Show();
        probe.Activate();
        Thread.Sleep(400);

        probe.Hide();
        Thread.Sleep(400);

        var after = NativeMethods.GetFocusedControl(target);
        var foreground = NativeMethods.GetForegroundWindow();

        Log.Info($"焦点自检: 目标 0x{target.ToInt64():X}");
        Log.Info($"焦点自检: 抢焦点前 焦点控件类名=[{before.ClassName}]");
        Log.Info($"焦点自检: 收起后   焦点控件类名=[{after.ClassName}]  前台 0x{foreground.ToInt64():X}");

        try { proc?.Kill(); } catch { }
        try { System.IO.File.Delete(temp); } catch { }
    }

    /// <summary>把设置里的开机自启同步到注册表。启动时跑一次，开关时跑一次。</summary>
    private void SyncAutoStart()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        var ok = StartupRegistrar.Set(_settings.AutoStart, exe);
        Log.Info($"开机自启 {(_settings.AutoStart ? "开启" : "关闭")}，写入注册表{(ok ? "成功" : "失败")}。");
    }

    private void OnAutoStartToggled(bool enabled)
    {
        _settings.AutoStart = enabled;
        _settings.Save(AppPaths.SettingsPath);
        SyncAutoStart();
        _tray?.Notify("开机自启", enabled ? "已开启，下次开机自动运行" : "已关闭");
    }

    /// <summary>打开手写便签窗口。保存后直接入库并固定。</summary>
    private void OpenNoteWindow()
    {
        if (_clips is null) return;
        if (Dispatcher.HasShutdownStarted) return;

        HidePanel();

        var editor = new NoteWindow();
        var saved = editor.ShowDialog();

        if (saved == true && !string.IsNullOrWhiteSpace(editor.Result))
        {
            _clips.AddNote(editor.Result);
            Log.Info($"新增便签 {editor.Result.Length} 字");
        }
    }

    /// <summary>打开预览窗口。面板保持显示，改完写回库。</summary>
    private void OnPreviewRequested(ClipRecord clip)
    {
        if (_clips is null) return;
        if (Dispatcher.HasShutdownStarted) return;

        // 注意：不隐藏面板。预览是「在面板上叠加一层」，关掉面板会让用户失去上下文。
        var window = new PreviewWindow(clip);
        window.ShowDialog();

        if (window.Saved)
        {
            _clips.UpdateText(clip.Id, window.Result);
            Log.Info($"预览中修改了 #{clip.Id} 的内容，{window.Result.Length} 字");
        }
    }

    /// <summary>检查更新：读 version.json，比对版本，确认后下载并启动安装程序。</summary>
    private async void OnCheckUpdate()
    {
        var (info, error) = await UpdateChecker.CheckAsync(_settings.UpdateEndpoint);

        if (error is not null)
        {
            MessageBox.Show(error, "检查更新", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (info is null)
        {
            MessageBox.Show($"已是最新版本（{AppInfo.Version}）。", "检查更新",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : "\n\n" + info.Notes;
        var confirm = MessageBox.Show(
            $"发现新版本 {info.Version}（当前 {AppInfo.Version}）{notes}\n\n现在下载并安装？",
            "发现新版本", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"WinPaste-{info.Version}-Setup.exe");
            await UpdateChecker.DownloadAsync(info.Url, path);
            Log.Info($"新版本已下载: {path}");

            UpdateChecker.LaunchInstaller(path);
            Log.Info("安装程序已启动，退出当前实例");
            Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("下载更新失败", ex);
            MessageBox.Show("下载失败：" + ex.Message, "检查更新",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnFeedback()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                AppInfo.RepoUrl + "/issues/new") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("打开反馈页面失败", ex);
        }
    }

    private void OnTelemetryToggled(bool enabled)
    {
        _settings.TelemetryEnabled = enabled;
        _settings.Save(AppPaths.SettingsPath);
        Telemetry.Enabled = enabled;
        Log.Info($"匿名统计: {(enabled ? "开启" : "关闭")}");
    }

    private void OnGlassToggled(bool enabled)
    {
        _settings.GlassEffect = enabled;
        _settings.Save(AppPaths.SettingsPath);

        var applied = _panel?.SetGlass(enabled) ?? false;

        if (enabled && !applied)
        {
            _settings.GlassEffect = false;
            _settings.Save(AppPaths.SettingsPath);
            _tray?.Notify("毛玻璃不可用", "当前系统不支持背景材质，已保持纯白背景。");
            Log.Error("毛玻璃启用失败，已回退为纯白。");
            return;
        }

        Log.Info($"毛玻璃效果: {(enabled ? "开启" : "关闭")}");
    }

    private void OnPanelHeightChanged(double percent)
    {
        _settings.PanelHeightPercent = Math.Clamp(percent, 15, 85);
        _settings.Save(AppPaths.SettingsPath);
        Log.Info($"面板高度调整为 {_settings.PanelHeightPercent}%");
    }

    private void OnPinToggled(ClipRecord clip)    {
        if (_clips is null) return;

        var wasPinned = clip.Pinned;
        _clips.TogglePin(clip);
        _panel?.ShowToast(wasPinned ? "已从收藏夹移除" : "已添加到收藏夹", 1600);
    }

    private readonly List<long> _pendingDeletes = new();

    /// <summary>
    /// 删除先软删（从列表隐藏），3 秒后才真正落库。这样 Ctrl+Z 才有东西可撤销。
    /// </summary>
    private void OnDeleteRequested(ClipRecord clip)
    {
        if (_clips is null) return;

        _clips.Hide(clip.Id);
        _pendingDeletes.Add(clip.Id);

        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3)
        };

        timer.Tick += (_, _) =>
        {
            timer.Stop();

            // 撤销时会先从 _pendingDeletes 移除，这里就取不到，自然跳过
            if (_pendingDeletes.Remove(clip.Id))
                _clips?.CommitDelete(clip.Id);
        };

        timer.Start();
    }

    private void OnUndoDelete()
    {
        if (_clips is null || _pendingDeletes.Count == 0) return;

        var id = _pendingDeletes[^1];
        _pendingDeletes.RemoveAt(_pendingDeletes.Count - 1);
        _clips.Unhide(id);
        _panel?.ShowToast("已恢复", 1500);
    }

    /// <summary>
    /// 面板不抢焦点时收不到 Deactivated，只能靠全局左键钩子判断「点了面板外面」。
    /// 面板内部空白处的关闭由 PanelWindow 自己处理。
    /// </summary>
    private void StartOutsideClickWatcher()
    {
        _mouseWatcher = new MouseClickWatcher();
        if (!_mouseWatcher.IsActive)
        {
            Log.Error("全局鼠标钩子安装失败，面板只能靠 Esc / 热键关闭。");
            return;
        }

        _mouseWatcher.LeftButtonDown += OnGlobalLeftClick;
        Log.Info("全局鼠标钩子已安装。");
    }

    /// <summary>
    /// 键盘钩子只为两件事：单按 Alt 显示序号、Alt+数字直接粘贴。
    /// 面板不抢焦点，普通按键到不了它，只能从系统层面看。
    /// </summary>
    private void StartKeyboardWatcher()
    {
        _keyboardWatcher = new KeyboardWatcher();
        if (!_keyboardWatcher.IsActive)
        {
            Log.Error("全局键盘钩子安装失败，Alt 序号功能不可用。");
            return;
        }

        _keyboardWatcher.AltPressed += OnAltPressed;
        _keyboardWatcher.AltReleased += OnAltReleased;
        _keyboardWatcher.AltOtherKey += OnAltOtherKey;
        _keyboardWatcher.AltDigit += OnAltDigit;
        _keyboardWatcher.AltD += OnAltD;
        _keyboardWatcher.AltF += OnAltF;
        _keyboardWatcher.NavKey += OnNavKey;
        Log.Info("全局键盘钩子已安装。");
    }

    /// <summary>Alt+D：往左转一格（剪贴板 → 收藏夹 → 搜索 → 剪贴板）。</summary>
    private bool OnAltD()
    {
        if (_panel is null || !_panel.IsVisible) return false;

        var panel = _panel;
        Dispatcher.BeginInvoke(new Action(panel.CycleBackward));
        return true;
    }

    /// <summary>Alt+F：往右转一格（搜索 → 收藏夹 → 剪贴板 → 搜索）。</summary>
    private bool OnAltF()
    {
        if (_panel is null || !_panel.IsVisible) return false;

        var panel = _panel;
        Dispatcher.BeginInvoke(new Action(panel.CycleForward));
        return true;
    }

    /// <summary>裸方向键 / 回车：0=左 1=右 2=Home 3=End 4=Enter。</summary>
    private bool OnNavKey(int nav)
    {
        if (_panel is null || !_panel.IsVisible) return false;

        // 面板自己已经有焦点时，交给它原本的键位处理，避免和输入框抢方向键
        if (_panel.IsActive) return false;

        var panel = _panel;

        // 钩子回调里不做界面工作，丢回 UI 队列，避免拖慢系统输入
        Dispatcher.BeginInvoke(new Action(() =>
        {
            switch (nav)
            {
                case 0: panel.MoveSelection(-1); break;
                case 1: panel.MoveSelection(1); break;
                case 2: panel.JumpSelection(false); break;
                case 3: panel.JumpSelection(true); break;
                case 4: panel.ActivateSelected(); break;
                case 5: panel.PreviewSelected(); break; // 空格打开预览
            }
        }));

        return true;
    }

    /// <summary>按住 Alt：把序号铺出来。松开就收回，像按住一个修饰键。</summary>
    private void OnAltPressed()
    {
        if (_panel is null || !_panel.IsVisible) return;
        _panel.ShowNumbers();
    }

    private void OnAltReleased()
    {
        _panel?.HideNumbers();
    }

    /// <summary>按住 Alt 期间按了别的键（Tab、V 之类），先把序号撤掉。</summary>
    private void OnAltOtherKey()
    {
        _panel?.HideNumbers();
    }

    private bool OnAltDigit(int index)
    {
        if (_panel is null || !_panel.IsVisible) return false;

        var panel = _panel;

        // 序号没显示也照粘——只要面板开着且 Alt 是按着的，意图就是「用这个序号」
        Dispatcher.BeginInvoke(new Action(() =>
        {
            Log.Info($"Alt+{index + 1} 快选");
            panel.PasteByIndex(index);
        }));

        return true;
    }

    private void OnGlobalLeftClick(int x, int y)
    {
        if (_panel is null || !_panel.IsVisible) return;

        // 右键菜单弹出时，它的落点在面板矩形之外；不跳过就会在点菜单项时把面板关掉
        if (_panel.IsMenuOpen) return;

        if (_panelHwnd == IntPtr.Zero) return;
        if (!NativeMethods.GetWindowRect(_panelHwnd, out var rect)) return;

        var inside = x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
        if (!inside) HidePanel();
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
            // 记下唤起前的窗口，回车粘贴要还给它
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground != IntPtr.Zero && foreground != _panelHwnd) _targetHwnd = foreground;

            // 同时记下它内部哪个控件握着键盘焦点，粘之前要还回去
            _savedFocus = _targetHwnd == IntPtr.Zero
                ? IntPtr.Zero
                : NativeMethods.GetFocusedControl(_targetHwnd).Focus;

            _panel.SetClips(_clips?.Snapshot() ?? Array.Empty<ClipRecord>());
            _panel.PrepareForShow();
            _panel.Opacity = 0;
            _panel.Show();
            _panel.DockToBottom((int)Math.Round(_settings.PanelHeightPercent));
            _panel.Opacity = 1;

            // 关键：不抢焦点、不把光标塞进搜索框。
            // 用户可能正在别的输入框里打字，一抢就等于打断他；要输入得自己点搜索框。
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
        _panel?.HideNumbers();
        _panel?.Hide();

        // 收起后立刻锁回「永不抢焦点」，下次唤起不会打断用户输入
        _panel?.LockNoActivate();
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
            _messageSource?.RemoveHook(WndProc);
            _messageSource?.Dispose();
            if (_hwnd != IntPtr.Zero) NativeMethods.RemoveClipboardFormatListener(_hwnd);
        }
        catch (Exception ex)
        {
            Log.Error("释放热键失败", ex);
        }

        _tray?.Dispose();
        _mouseWatcher?.Dispose();
        _keyboardWatcher?.Dispose();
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
