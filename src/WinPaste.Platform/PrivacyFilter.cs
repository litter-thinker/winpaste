using System.Runtime.InteropServices;

namespace WinPaste.Platform;

/// <summary>
/// 隐私过滤。密码管理器（1Password / Bitwarden / KeePass）复制密码时会放置特殊格式，
/// 声明「不要记录我」。忽略它就是泄露用户密码，属于硬性要求，不可跳过。
/// </summary>
public static class PrivacyFilter
{
    private const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private const string HistoryFormat = "CanIncludeInClipboardHistory";

    public static bool IsExcluded()
    {
        try
        {
            var exclude = NativeMethods.RegisterClipboardFormatW(ExcludeFormat);
            if (exclude != 0 && NativeMethods.IsClipboardFormatAvailable(exclude))
                return true;

            var history = NativeMethods.RegisterClipboardFormatW(HistoryFormat);
            if (history != 0 && NativeMethods.IsClipboardFormatAvailable(history))
            {
                // 该格式存在时值为 DWORD：0 = 不要记录，1 = 允许
                var value = ReadDword(history);
                if (value == 0) return true;
            }
        }
        catch
        {
            // 判断失败时按「不排除」处理并继续走常规流程，不因隐私检查本身崩溃
        }

        return false;
    }

    private static int? ReadDword(uint format)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (!NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(8);
                continue;
            }

            try
            {
                var handle = NativeMethods.GetClipboardData(format);
                if (handle == IntPtr.Zero) return null;

                var ptr = NativeMethods.GlobalLock(handle);
                if (ptr == IntPtr.Zero) return null;

                try
                {
                    return Marshal.ReadInt32(ptr);
                }
                finally
                {
                    NativeMethods.GlobalUnlock(handle);
                }
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }

        return null;
    }
}
