using System.Diagnostics;

namespace WinPaste.Setup;

internal sealed class SetupForm : Form
{
    private readonly Label _status;
    private readonly ProgressBar _progress;
    private readonly Button _installButton;
    private readonly Button _cancelButton;
    private readonly CheckBox _desktopShortcut;
    private readonly CheckBox _autoStart;

    public SetupForm()
    {
        Text = $"WinPaste {Program.Version} 安装程序";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(520, 330);
        BackColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9F);

        var title = new Label
        {
            Text = "WinPaste",
            Font = new Font("Microsoft YaHei UI", 20F, FontStyle.Bold),
            ForeColor = Color.FromArgb(0x1D, 0x4E, 0xD8),
            Location = new Point(32, 28),
            AutoSize = true
        };

        var subtitle = new Label
        {
            Text = $"Windows 剪贴板历史工具 · 版本 {Program.Version}",
            ForeColor = Color.FromArgb(0x6B, 0x72, 0x80),
            Location = new Point(34, 78),
            AutoSize = true
        };

        var pathLabel = new Label
        {
            Text = "安装到：" + Program.InstallDir,
            ForeColor = Color.FromArgb(0x9C, 0xA3, 0xAF),
            Location = new Point(34, 108),
            Size = new Size(460, 20),
            AutoEllipsis = true
        };

        _desktopShortcut = new CheckBox
        {
            Text = "创建桌面快捷方式",
            Checked = true,
            Location = new Point(34, 140),
            AutoSize = true
        };

        _autoStart = new CheckBox
        {
            Text = "开机自动启动",
            Checked = true,
            Location = new Point(34, 168),
            AutoSize = true
        };

        _progress = new ProgressBar
        {
            Location = new Point(34, 205),
            Size = new Size(452, 6),
            Style = ProgressBarStyle.Continuous,
            Minimum = 0,
            Maximum = 100
        };

        _status = new Label
        {
            Text = "准备就绪",
            ForeColor = Color.FromArgb(0x6B, 0x72, 0x80),
            Location = new Point(34, 220),
            AutoSize = true
        };

        _installButton = new Button
        {
            Text = "安装",
            Location = new Point(306, 262),
            Size = new Size(86, 34),
            BackColor = Color.FromArgb(0x25, 0x63, 0xEB),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        _installButton.FlatAppearance.BorderSize = 0;
        _installButton.Click += (_, _) => Install();

        _cancelButton = new Button
        {
            Text = "取消",
            Location = new Point(400, 262),
            Size = new Size(86, 34),
            FlatStyle = FlatStyle.Flat
        };
        _cancelButton.Click += (_, _) => Close();

        Controls.AddRange(new Control[]
        {
            title, subtitle, pathLabel, _desktopShortcut, _autoStart,
            _progress, _status, _installButton, _cancelButton
        });
    }

    private void Install()
    {
        _installButton.Enabled = false;
        _cancelButton.Enabled = false;

        try
        {
            Installer.Run(_desktopShortcut.Checked, _autoStart.Checked, Step, launch: true);

            MessageBox.Show(
                $"WinPaste {Program.Version} 安装完成。\n\n按 Alt+V 唤起面板。",
                "安装完成", MessageBoxButtons.OK, MessageBoxIcon.Information);

            Close();
        }
        catch (Exception ex)
        {
            _status.Text = "安装失败：" + ex.Message;
            _status.ForeColor = Color.FromArgb(0xDC, 0x26, 0x26);
            _installButton.Enabled = true;
            _cancelButton.Enabled = true;
        }
    }

    private void Step(string text, int percent)
    {
        _status.Text = text;
        _progress.Value = percent;
        _status.Refresh();
        _progress.Refresh();
        System.Windows.Forms.Application.DoEvents();
    }
}
