using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;

namespace WinPaste.App;

/// <summary>
/// 应用图标：蓝底圆角方块 + 白色剪贴板，多尺寸打包成 ICO。
/// 全部用矢量绘制后光栅化，任意尺寸都清晰，不依赖外部图片资源。
/// </summary>
internal static class IconGenerator
{
    private static readonly int[] Sizes = { 16, 24, 32, 48, 64, 128, 256 };

    public static void Write(string path)
    {
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var frames = new List<byte[]>();
        foreach (var size in Sizes) frames.Add(Render(size));

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        // ICONDIR
        writer.Write((short)0);      // reserved
        writer.Write((short)1);      // type = icon
        writer.Write((short)Sizes.Length);

        var offset = 6 + 16 * Sizes.Length;
        for (var i = 0; i < Sizes.Length; i++)
        {
            var size = Sizes[i] >= 256 ? 0 : Sizes[i];
            writer.Write((byte)size);          // width
            writer.Write((byte)size);          // height
            writer.Write((byte)0);             // color count
            writer.Write((byte)0);             // reserved
            writer.Write((short)1);            // planes
            writer.Write((short)32);           // bit count
            writer.Write(frames[i].Length);
            writer.Write(offset);
            offset += frames[i].Length;
        }

        foreach (var frame in frames) writer.Write(frame);
    }

    private static byte[] Render(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var radius = size * 0.24;

            // 底板：蓝色渐变
            var background = new LinearGradientBrush(
                Color.FromRgb(0x3B, 0x82, 0xF6),
                Color.FromRgb(0x1D, 0x4E, 0xD8),
                45);
            dc.DrawRoundedRectangle(background, null, new Rect(0, 0, size, size), radius, radius);

            // 剪贴板主体
            var boardRect = new Rect(size * 0.26, size * 0.28, size * 0.48, size * 0.50);
            var white = new SolidColorBrush(Colors.White);
            dc.DrawRoundedRectangle(white, null, boardRect, size * 0.07, size * 0.07);

            // 顶部夹子
            var clipRect = new Rect(size * 0.40, size * 0.20, size * 0.20, size * 0.11);
            dc.DrawRoundedRectangle(white, null, clipRect, size * 0.04, size * 0.04);

            // 内容线条：小尺寸省略，避免糊成一团
            if (size >= 24)
            {
                var line = new SolidColorBrush(Color.FromRgb(0xBF, 0xD6, 0xFE));
                var thickness = Math.Max(1.2, size * 0.035);
                var left = size * 0.33;
                var width = size * 0.34;

                for (var i = 0; i < 3; i++)
                {
                    var top = size * (0.42 + i * 0.11);
                    var w = i == 2 ? width * 0.62 : width;
                    dc.DrawRoundedRectangle(line, null, new Rect(left, top, w, thickness),
                        thickness / 2, thickness / 2);
                }
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var memory = new MemoryStream();
        encoder.Save(memory);
        return memory.ToArray();
    }
}
