using System.Drawing;
using WinPaste.Platform;
using Forms = System.Windows.Forms;

namespace WinPaste.App;

/// <summary>
/// 托盘图标与右键菜单：打开面板 / 快捷键切换 / 暂停收录 / 退出。
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Dictionary<string, Forms.ToolStripMenuItem> _hotkeyItems = new();
    private readonly Forms.ToolStripMenuItem _pauseItem;
    private bool _paused;

    public TrayController(
        Action onOpen,
        Action onNewNote,
        Action onExit,
        IReadOnlyList<HotkeyPreset> hotkeyPresets,
        string currentHotkeyId,
        Action<string> onHotkeyPicked,
        Action<bool> onPauseToggled,
        bool autoStartEnabled,
        Action<bool> onAutoStartToggled,
        bool glassEnabled,
        Action<bool> onGlassToggled)
    {
        _menu = new Forms.ContextMenuStrip();

        _menu.Items.Add("打开面板", null, (_, _) => onOpen());
        _menu.Items.Add("写一条便签", null, (_, _) => onNewNote());

        var hotkeyMenu = new Forms.ToolStripMenuItem("快捷键");
        foreach (var preset in hotkeyPresets)
        {
            var item = new Forms.ToolStripMenuItem(preset.Display)
            {
                Checked = preset.Id == currentHotkeyId,
                CheckOnClick = false,
                Tag = preset.Id
            };
            item.Click += (_, _) => onHotkeyPicked(preset.Id);
            _hotkeyItems[preset.Id] = item;
            hotkeyMenu.DropDownItems.Add(item);
        }

        _menu.Items.Add(hotkeyMenu);

        _pauseItem = new Forms.ToolStripMenuItem("暂停收录");
        _pauseItem.Click += (_, _) =>
        {
            _paused = !_paused;
            _pauseItem.Checked = _paused;
            _pauseItem.Text = _paused ? "恢复收录" : "暂停收录";
            _icon.Text = _paused ? "WinPaste（已暂停）" : "WinPaste";
            onPauseToggled(_paused);
        };
        _menu.Items.Add(_pauseItem);

        var autoStartItem = new Forms.ToolStripMenuItem("开机自启")
        {
            Checked = autoStartEnabled,
            CheckOnClick = false
        };
        autoStartItem.Click += (_, _) =>
        {
            autoStartItem.Checked = !autoStartItem.Checked;
            onAutoStartToggled(autoStartItem.Checked);
        };
        _menu.Items.Add(autoStartItem);

        var glassItem = new Forms.ToolStripMenuItem("毛玻璃效果")
        {
            Checked = glassEnabled,
            CheckOnClick = false
        };
        glassItem.Click += (_, _) =>
        {
            glassItem.Checked = !glassItem.Checked;
            onGlassToggled(glassItem.Checked);
        };
        _menu.Items.Add(glassItem);

        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("退出", null, (_, _) => onExit());

        _icon = new Forms.NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "WinPaste",
            Visible = true,
            ContextMenuStrip = _menu
        };

        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) onOpen();
        };
    }

    public void UpdateHotkeyChecks(string activeId)
    {
        foreach (var (id, item) in _hotkeyItems)
            item.Checked = id == activeId;
    }

    /// <summary>
    /// Win11 默认把新托盘图标收进折叠区，用户看不见。启动时给一次气泡提示，
    /// 否则他会以为程序没打开——这是「双击后毫无反应」的主因。
    /// </summary>
    public void Notify(string title, string text, int milliseconds = 4000)
    {
        try
        {
            _icon.ShowBalloonTip(milliseconds, title, text, Forms.ToolTipIcon.Info);
        }
        catch
        {
            // 通知被系统关闭时静默失败，不影响主流程
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
