using System.Windows;
using System.Windows.Input;
using WinPaste.Data;

namespace WinPaste.App;

/// <summary>
/// 内容预览 / 轻编辑。文字可改，图片只看。
/// 定位是「精简版记事本」：只改文字本身，不碰字体、排版这些。
/// </summary>
public partial class PreviewWindow : Window
{
    private readonly ClipRecord _clip;
    private readonly string _original;

    public bool Saved { get; private set; }
    public string Result { get; private set; } = "";

    public PreviewWindow(ClipRecord clip)
    {
        InitializeComponent();

        _clip = clip;
        _original = clip.Content ?? "";
        Result = _original;

        if (clip.Kind == "image")
        {
            TitleText.Text = $"图片预览 · {clip.Content}";
            Editor.Visibility = Visibility.Collapsed;
            SaveButton.Visibility = Visibility.Collapsed;

            var bitmap = ImageStore.Load(clip.ImagePath);
            if (bitmap is not null)
            {
                Picture.Source = bitmap;
                Picture.Visibility = Visibility.Visible;
            }
            else
            {
                TitleText.Text = "图片文件已丢失";
            }
        }
        else
        {
            TitleText.Text = "预览（可直接修改内容）";
            Editor.Text = _original;
            Editor.TextChanged += (_, _) => UpdateCounter();
            UpdateCounter();
        }

        SaveButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; Commit(); };
        CancelButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; Close(); };

        // 只让标题区拖动窗口。
        // 之前是在整个窗口上挂 DragMove，它会进入模态拖拽循环，
        // 把按钮的 MouseLeftButtonUp 直接吞掉——表现就是「点保存/关闭没反应」。
        HeaderArea.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        Loaded += (_, _) =>
        {
            if (clip.Kind != "image")
            {
                Editor.Focus();
                Editor.CaretIndex = Editor.Text.Length;
            }
        };
    }

    private void UpdateCounter()
    {
        CounterText.Text = $"{Editor.Text.Length} 字";
    }

    private void Commit()
    {
        if (_clip.Kind == "image")
        {
            Close();
            return;
        }

        Result = Editor.Text;

        if (Result == _original)
        {
            Close();
            return;
        }

        Saved = true;
        Close();
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        // Enter 直接保存，Shift+Enter 换行。
        // 剪贴板内容多为片段，保存远比插入空行常用。
        if (e.Key == System.Windows.Input.Key.Enter &&
            (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            Commit();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }
}
