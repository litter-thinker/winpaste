using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace WinPaste.Setup;

internal static class Program
{
    internal const string AppName = "WinPaste";
    internal const string Publisher = "WinPaste";

    internal static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    internal static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

    internal static string ExePath => Path.Combine(InstallDir, AppName + ".exe");

    [STAThread]
    private static void Main(string[] args)
    {
        var silent = args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));

        if (args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            Installer.Uninstall(silent);
            return;
        }

        if (silent)
        {
            try
            {
                Installer.Run(desktopShortcut: true, autoStart: true, progress: null, launch: false, silentRuntimeOk: true);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.Exit(1);
            }
            return;
        }

        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        System.Windows.Forms.Application.Run(new SetupForm());
    }
}

/// <summary>安装/卸载的实际步骤，UI 和静默模式共用。</summary>
internal static class Installer
{
    public static void Run(bool desktopShortcut, bool autoStart, Action<string, int>? progress, bool launch, bool silentRuntimeOk = false)
    {
        progress?.Invoke("正在关闭已运行的 WinPaste…", 10);
        foreach (var process in Process.GetProcessesByName(Program.AppName))
        {
            try { process.Kill(); process.WaitForExit(3000); } catch { }
        }

        progress?.Invoke("正在复制程序文件…", 30);
        Directory.CreateDirectory(Program.InstallDir);
        ExtractPayload();
        CopySelfAsUninstaller();

        progress?.Invoke("正在创建快捷方式…", 65);
        Shortcuts.Create(desktopShortcut);

        progress?.Invoke("正在写入注册表…", 80);
        UninstallEntry(Program.Version);
        StartupRegistration.Apply(autoStart);

        progress?.Invoke("安装完成", 100);

        if (launch)
            Process.Start(new ProcessStartInfo(Program.ExePath) { UseShellExecute = true });
    }

    public static void Uninstall(bool silent)
    {
        try
        {
            foreach (var process in Process.GetProcessesByName(Program.AppName))
            {
                try { process.Kill(); process.WaitForExit(3000); } catch { }
            }

            Shortcuts.DeleteAll();
            RemoveUninstallEntry();
            StartupRegistration.Remove();

            // 正在运行的卸载程序本身也在安装目录里，Windows 不允许删运行中的文件，
            // 先把自己改名移走，再整目录删除。
            var self = Environment.ProcessPath;
            if (self is not null &&
                self.StartsWith(Program.InstallDir, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var moved = Path.Combine(Path.GetTempPath(), $"wp_uninstall_{Guid.NewGuid():N}.exe");
                    File.Move(self, moved);

                    // 进程的工作目录如果还在安装目录里，目录删不掉
                    Environment.CurrentDirectory = Path.GetTempPath();
                }
                catch
                {
                    // 改名失败就退回逐文件删除
                }
            }

            if (Directory.Exists(Program.InstallDir))
                Directory.Delete(Program.InstallDir, recursive: true);

            if (!silent)
                MessageBox.Show("WinPaste 已卸载。", "卸载完成",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            if (!silent)
                MessageBox.Show($"卸载时出错：{ex.Message}", "卸载失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void ExtractPayload()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));

        if (name is null)
            throw new InvalidOperationException("安装包内缺少程序文件，可能下载不完整。");

        using var source = assembly.GetManifestResourceStream(name)!;
        using var archive = new System.IO.Compression.ZipArchive(source, System.IO.Compression.ZipArchiveMode.Read);

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;

            var target = Path.Combine(Program.InstallDir, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = File.Create(target);
            input.CopyTo(output);
        }
    }


    /// <summary>
    /// 检查 .NET 8 桌面运行时是否已安装。
    /// 不能只看 Program Files —— 有的机器装在用户目录（dotnet 的 --install-dir 或 SDK 安装器）。
    /// </summary>
    private static bool HasDesktopRuntime()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet", "shared"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "dotnet", "shared"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "shared")
        };

        foreach (var root in roots)
        {
            try
            {
                var desktop = Path.Combine(root, "Microsoft.WindowsDesktop.App");
                if (!Directory.Exists(desktop)) continue;

                if (Directory.GetDirectories(desktop)
                    .Select(Path.GetFileName)
                    .Any(n => n is not null && n.StartsWith("8.", StringComparison.Ordinal)))
                    return true;
            }
            catch
            {
                // 某个路径没权限就跳过
            }
        }

        return false;
    }

    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinPaste";

    /// <summary>把安装器自己复制一份到安装目录，卸载时就不依赖原始下载文件了。</summary>
    private static void CopySelfAsUninstaller()
    {
        try
        {
            var self = Environment.ProcessPath;
            if (self is null) return;

            var target = Path.Combine(Program.InstallDir, "Uninstall.exe");
            if (string.Equals(self, target, StringComparison.OrdinalIgnoreCase)) return;

            // 安装器体积大时（自带运行时）不再复制一份，避免安装目录翻倍。
            // 这种情况下卸载指向原始安装包路径。
            if (new FileInfo(self).Length > 20L * 1024 * 1024) return;

            File.Copy(self, target, overwrite: true);
        }
        catch
        {
            // 复制失败就继续用原始安装包路径卸载
        }
    }

    private static void UninstallEntry(string version)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UninstallKey);
        if (key is null) return;

        var localUninstaller = Path.Combine(Program.InstallDir, "Uninstall.exe");
        var uninstallString = File.Exists(localUninstaller)
            ? $"\"{localUninstaller}\" --uninstall"
            : $"\"{Environment.ProcessPath}\" --uninstall";

        key.SetValue("DisplayName", "WinPaste");
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", Program.Publisher);
        key.SetValue("DisplayIcon", Program.ExePath);
        key.SetValue("InstallLocation", Program.InstallDir);
        key.SetValue("UninstallString", uninstallString);
        key.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);

        try
        {
            var sizeKb = (int)(new FileInfo(Program.ExePath).Length / 1024);
            key.SetValue("EstimatedSize", sizeKb, Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch
        {
            // 体积信息拿不到就算了
        }
    }

    private static void RemoveUninstallEntry()
    {
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
    }
}

/// <summary>快捷方式（开始菜单 / 桌面），走 WScript.Shell。</summary>
internal static class Shortcuts
{
    private static string StartMenuPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Program.AppName + ".lnk");

    private static string DesktopPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Program.AppName + ".lnk");

    public static void Create(bool desktop)
    {
        CreateOne(StartMenuPath);
        if (desktop) CreateOne(DesktopPath);
    }

    private static void CreateOne(string linkPath)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return;

        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic link = shell.CreateShortcut(linkPath);

        link.TargetPath = Program.ExePath;
        link.WorkingDirectory = Program.InstallDir;
        link.IconLocation = Program.ExePath + ",0";
        link.Description = "WinPaste 剪贴板历史";
        link.Save();

        Marshal.FinalReleaseComObject(link);
        Marshal.FinalReleaseComObject(shell);
    }

    public static void DeleteAll()
    {
        foreach (var path in new[] { StartMenuPath, DesktopPath })
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return;

            if (enabled) key.SetValue(Program.AppName, $"\"{Program.ExePath}\"");
            else key.DeleteValue(Program.AppName, throwOnMissingValue: false);
        }
        catch
        {
            // 自启失败不影响安装
        }
    }

    public static void Remove() => Apply(false);
}
