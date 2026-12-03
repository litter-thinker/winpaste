using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinPaste.Core;

namespace WinPaste.App;

/// <summary>
/// 剪贴板图片的读写与落盘。
/// 原图和缩略图都存 %LOCALAPPDATA%\WinPaste\images，文件名是像素哈希，
/// 同一张图重复复制不会产生第二份文件。
/// </summary>
internal static class ImageStore
{
    private const int ThumbWidth = 360;

    /// <summary>从剪贴板读图。必须在 STA（UI）线程调用，读完立刻冻结以便跨线程使用。</summary>
    public static BitmapSource? TryReadClipboard()
    {
        try
        {
            if (!System.Windows.Clipboard.ContainsImage()) return null;

            var source = System.Windows.Clipboard.GetImage();
            if (source is null) return null;

            if (source.CanFreeze) source.Freeze();
            return source;
        }
        catch (Exception ex)
        {
            Log.Error("读取剪贴板图片失败", ex);
            return null;
        }
    }

    public static (string Full, string Thumb, int Width, int Height, string Hash)? Save(BitmapSource source)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ImagesDir);

            // 统一按 Bgra32 取像素，保证同一张图在不同来源下哈希一致
            var normalized = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            var stride = normalized.PixelWidth * 4;
            var pixels = new byte[stride * normalized.PixelHeight];
            normalized.CopyPixels(pixels, stride, 0);

            var hash = Convert.ToHexString(SHA256.HashData(pixels).AsSpan(0, 16)).ToLowerInvariant();

            var full = Path.Combine(AppPaths.ImagesDir, hash + ".png");
            if (!File.Exists(full)) SavePng(source, full);

            var thumb = Path.Combine(AppPaths.ImagesDir, hash + "_t.png");
            if (!File.Exists(thumb))
            {
                var scale = Math.Min(1.0, (double)ThumbWidth / source.PixelWidth);
                var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
                SavePng(scaled, thumb);
            }

            return (full, thumb, source.PixelWidth, source.PixelHeight, hash);
        }
        catch (Exception ex)
        {
            Log.Error("保存剪贴板图片失败", ex);
            return null;
        }
    }

    public static BitmapSource? Load(string? path, int decodeWidth = 0)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public static void DeleteFiles(string? fullPath, string? thumbPath)
    {
        foreach (var path in new[] { fullPath, thumbPath })
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 文件被占用时忽略，下次淘汰再清
            }
        }
    }

    private static void SavePng(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
