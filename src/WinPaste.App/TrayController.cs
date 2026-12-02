using System.Drawing;
using Forms = System.Windows.Forms;

namespace WinPaste.App;

/// <summary>
/// 托盘图标与右键菜单。首版只给「打开面板」与「退出」，
/// 暂停收录 / 设置在阶段 6、设置页在阶段 4 之后补上，不摆死链接。
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;

    public TrayController(Action onOpen, Action onExit)
    {
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("打开面板", null, (_, _) => onOpen());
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
