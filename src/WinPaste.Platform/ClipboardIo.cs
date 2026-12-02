using System.Runtime.InteropServices;

namespace WinPaste.Platform;

/// <summary>
/// 剪贴板读写。走原生 Win32 而不是 WPF 的 Clipboard，原因有三：
/// 1) 剪贴板是全局独占资源，必须自己控制重试节奏；
/// 2) 需要读取格式列表判断隐私标记；
/// 3) 后续接图片时不必换实现。
/// </summary>
public static class ClipboardIo
{
    private const int Retries = 12;
    private const int RetryDelayMs = 8;

    /// <summary>带重试地读取文本。剪贴板被其他进程占用时返回 false，绝不抛异常。</summary>
    public static bool TryReadText(out string text)
    {
        text = "";

        if (!NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_UNICODETEXT))
            return false;

        for (var attempt = 0; attempt < Retries; attempt++)
        {
            if (!NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(RetryDelayMs);
                continue;
            }

            try
            {
                var handle = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
                if (handle == IntPtr.Zero) return false;

                var ptr = NativeMethods.GlobalLock(handle);
                if (ptr == IntPtr.Zero) return false;

                try
                {
                    var value = Marshal.PtrToStringUni(ptr);
                    if (value is null) return false;
                    text = value;
                    return true;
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

        return false;
    }

    /// <summary>写入文本。失败返回 false，由调用方决定是否提示。</summary>
    public static bool SetText(string text)
    {
        for (var attempt = 0; attempt < Retries; attempt++)
        {
            if (!NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(RetryDelayMs);
                continue;
            }

            try
            {
                if (!NativeMethods.EmptyClipboard()) return false;

                var bytes = (text.Length + 1) * 2;
                var hGlobal = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (UIntPtr)bytes);
                if (hGlobal == IntPtr.Zero) return false;

                var ptr = NativeMethods.GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero)
                {
                    NativeMethods.GlobalFree(hGlobal);
                    return false;
                }

                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                    Marshal.WriteInt16(ptr, text.Length * 2, 0);
                }
                finally
                {
                    NativeMethods.GlobalUnlock(hGlobal);
                }

                // 交给系统后不能再自己释放
                if (NativeMethods.SetClipboardData(NativeMethods.CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                {
                    NativeMethods.GlobalFree(hGlobal);
                    return false;
                }

                return true;
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }

        return false;
    }
}
