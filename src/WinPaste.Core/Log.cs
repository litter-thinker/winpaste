namespace WinPaste.Core;

/// <summary>
/// 极简文件日志。写入失败时静默，绝不因为记日志把程序搞崩。
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string _file = "";
    private const long MaxBytes = 1024L * 1024;

    public static void Init(string logDir)
    {
        try
        {
            Directory.CreateDirectory(logDir);
            _file = Path.Combine(logDir, "app.log");
            Info("==== WinPaste 启动 ====");
        }
        catch
        {
            // 日志不可用不影响主流程
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        if (string.IsNullOrEmpty(_file)) return;

        lock (Gate)
        {
            try
            {
                RotateIfNeeded();
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(_file, line);
            }
            catch
            {
                // 同上：日志失败不抛
            }
        }
    }

    private static void RotateIfNeeded()
    {
        if (!File.Exists(_file)) return;
        if (new FileInfo(_file).Length < MaxBytes) return;

        for (var i = 3; i >= 1; i--)
        {
            var src = i == 1 ? _file : $"{_file}.{i - 1}";
            var dst = $"{_file}.{i}";
            if (!File.Exists(src)) continue;
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(src, dst);
        }
    }
}
