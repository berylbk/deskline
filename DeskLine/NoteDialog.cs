using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DeskLine;

/// <summary>
/// A true rich-text memo editor: selected ranges can have different font sizes,
/// weights and foreground colors. WPF RTF preserves formatting across restarts.
/// Paper background color is independent from text color.
/// </summary>
public sealed class NoteDialog : Window
{
    private readonly RichTextBox _editor;
    private readonly Border _editorFrame;
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly bool _draftEnabled;
    private readonly string _draftFile;
    private readonly string _rtfDraftFile;
    private string _selectedColor;
    private Button? _boldButton;
    private bool _committing;

    public string NoteText => RichNoteCodec.PlainText(_editor.Document);
    public string RichTextRtf => RichNoteCodec.SaveRtf(_editor.Document);
    public string SelectedColor => _selectedColor;

    public NoteDialog(bool todo = false, string initial = "", string initialColor = "#FFF0AD", string? initialRtf = null)
    {
        Title = todo ? "DeskLine · 编辑待办" : "DeskLine · 编辑便签";
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/DeskLine.ico"));
        Width = 580;
        Height = 560;
        MinWidth = 445;
        MinHeight = 385;
        MaxHeight = SystemParameters.WorkArea.Height * 0.94;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        Background = Brushes.White;
        Foreground = Ink("#46463D");
        FontFamily = new FontFamily("Microsoft YaHei UI");
        _selectedColor = NoteColors.Normalize(initialColor);

        _draftEnabled = string.IsNullOrEmpty(initial) && string.IsNullOrEmpty(initialRtf);
        _draftFile = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskLine", "Drafts", todo ? "todo.txt" : "note.txt");
        _rtfDraftFile = System.IO.Path.ChangeExtension(_draftFile, ".rtf64");
        if (_draftEnabled)
        {
            try
            {
                if (File.Exists(_draftFile)) initial = File.ReadAllText(_draftFile);
                if (File.Exists(_rtfDraftFile)) initialRtf = File.ReadAllText(_rtfDraftFile);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var shell = new Grid { Margin = new Thickness(22, 17, 22, 18) };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 11) };
        header.Children.Add(new TextBlock
        {
            Text = "✦  编辑灵感便签", FontSize = 18.5,
            FontWeight = FontWeights.SemiBold, Foreground = Ink("#45544A")
        });
        header.Children.Add(new TextBlock
        {
            Text = "选中文字后更改字号、加粗或文字颜色；Ctrl + A 可设置整张便签。",
            FontSize = 11, Foreground = Ink("#7D887E"), Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetRow(header, 0);
        shell.Children.Add(header);

        var palette = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
        palette.Children.Add(new TextBlock { Text = "纸张颜色", FontSize = 11,
            Foreground = Ink("#70796D"), Margin = new Thickness(0, 0, 0, 4) });
        palette.Children.Add(NoteColors.CreatePicker(_selectedColor, picked =>
        {
            _selectedColor = picked;
            if (_editorFrame is { } frame) frame.Background = NoteColors.Paint(picked);
        }));
        Grid.SetRow(palette, 1);
        shell.Children.Add(palette);

        _editor = new RichTextBox
        {
            Document = RichNoteCodec.Load(initial, initialRtf),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 15,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(13, 13, 8, 13),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Ink("#3A3E36")
        };
        _editor.Document.PagePadding = new Thickness(0);
        _editorFrame = new Border
        {
            Background = NoteColors.Paint(_selectedColor), Child = _editor,
            CornerRadius = new CornerRadius(12),
            BorderBrush = Ink("#DBD6C1"), BorderThickness = new Thickness(1),
            ClipToBounds = true
        };
        Grid.SetRow(_editorFrame, 3);
        shell.Children.Add(_editorFrame);

        // Lightweight editor toolbar: range selection stays in the RichTextBox when
        // clicking non-focusable buttons, so inline formatting targets the right text.
        var format = new WrapPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        format.Children.Add(new TextBlock
        {
            Text = "字号", VerticalAlignment = VerticalAlignment.Center,
            Foreground = Ink("#676F66"), FontSize = 11, Margin = new Thickness(0, 0, 7, 0)
        });
        var sizePicker = new ComboBox
        {
            Width = 76, Height = 29, SelectedValuePath = "Content",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
            ToolTip = "选中一段文字后选择字号"
        };
        foreach (int size in new[] { 10, 12, 14, 15, 16, 18, 20, 22, 24, 28, 32, 36 })
            sizePicker.Items.Add(new ComboBoxItem { Content = size.ToString() });
        sizePicker.SelectedIndex = 3;
        sizePicker.SelectionChanged += (_, _) =>
        {
            if (sizePicker.SelectedItem is ComboBoxItem item &&
                double.TryParse(item.Content?.ToString(), out double size))
                SetSelection(TextElement.FontSizeProperty, size);
        };
        format.Children.Add(sizePicker);

        _boldButton = FormatButton("B", "加粗或取消加粗（Ctrl + B）", FontWeights.Bold, 34);
        _boldButton.Click += (_, _) =>
        {
            object current = _editor.Selection.GetPropertyValue(TextElement.FontWeightProperty);
            bool bold = current is FontWeight weight && weight.ToOpenTypeWeight() >= 600;
            SetSelection(TextElement.FontWeightProperty, bold ? FontWeights.Normal : FontWeights.Bold);
        };
        format.Children.Add(_boldButton);
        format.Children.Add(new Border { Width = 1, Height = 21, Margin = new Thickness(6, 0, 6, 0),
            Background = Ink("#DDDCD4"), VerticalAlignment = VerticalAlignment.Center });
        format.Children.Add(new TextBlock
        {
            Text = "文字颜色", FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Ink("#676F66"), Margin = new Thickness(0, 0, 6, 0)
        });
        foreach (var (name, hex) in new[]
        {
            ("深灰", "#3A3E36"), ("纯黑", "#171717"), ("柔白", "#FFFFFF"),
            ("莓红", "#C94554"), ("暖橙", "#D97728"), ("森林绿", "#26836A"),
            ("海蓝", "#336CB5"), ("柔紫", "#8A56A7")
        })
        {
            var dot = new Ellipse { Width = 16, Height = 16, Fill = Ink(hex),
                Stroke = Ink("#B7B7B0"), StrokeThickness = 0.7 };
            var button = new Button
            {
                Content = dot, Width = 25, Height = 29, Padding = new Thickness(0),
                BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                Margin = new Thickness(0, 0, 1, 0), Focusable = false,
                Cursor = Cursors.Hand, ToolTip = "文字颜色：" + name
            };
            string color = hex;
            button.Click += (_, _) => SetSelection(TextElement.ForegroundProperty, Ink(color));
            format.Children.Add(button);
        }
        var custom = FormatButton("⋯", "自定义文字颜色", FontWeights.Normal, 28);
        custom.Margin = new Thickness(2, 0, 0, 0);
        custom.Click += (_, _) => ChooseCustomColor();
        format.Children.Add(custom);
        Grid.SetRow(format, 2);
        shell.Children.Add(format);

        var bottom = new DockPanel { Margin = new Thickness(0, 13, 0, 0), LastChildFill = false };
        bottom.Children.Add(new TextBlock
        {
            Text = "Ctrl + Enter 保存  ·  自动保存草稿", FontSize = 10,
            Foreground = Ink("#858379"), VerticalAlignment = VerticalAlignment.Center
        });
        var save = new Button
        {
            Content = _draftEnabled ? "挂上晾衣绳" : "保存修改",
            MinWidth = 122, Height = 37, FontWeight = FontWeights.SemiBold,
            Background = Ink("#B8DDBB"), Foreground = Ink("#304B34"),
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand
        };
        save.Click += (_, _) => Commit();
        DockPanel.SetDock(save, Dock.Right);
        bottom.Children.Add(save);
        Grid.SetRow(bottom, 4);
        shell.Children.Add(bottom);
        Content = shell;

        Loaded += (_, _) =>
        {
            _editor.Focus();
            _editor.CaretPosition = _editor.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        };
        _editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            { Commit(); e.Handled = true; }
        };
        _draftTimer.Tick += (_, _) =>
        {
            _draftTimer.Stop();
            if (!_draftEnabled || _committing) return;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_draftFile)!);
                File.WriteAllText(_draftFile, NoteText);
                File.WriteAllText(_rtfDraftFile, RichTextRtf);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
        _editor.TextChanged += (_, _) =>
        {
            if (!_draftEnabled) return;
            _draftTimer.Stop();
            _draftTimer.Start();
        };
        Closed += (_, _) => _draftTimer.Stop();
    }

    private static SolidColorBrush Ink(string hex)
        => new((Color)ColorConverter.ConvertFromString(hex));

    private static Button FormatButton(string caption, string help, FontWeight weight, double width)
        => new()
        {
            Content = caption, ToolTip = help, Width = width, Height = 29,
            FontSize = 13, FontWeight = weight, Focusable = false,
            Background = Ink("#F7F7F3"), Foreground = Ink("#41493F"),
            BorderBrush = Ink("#DDDCD4"), BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };

    private void SetSelection(DependencyProperty property, object value)
    {
        _editor.Selection.ApplyPropertyValue(property, value);
        _editor.Focus();
    }

    private void ChooseCustomColor()
    {
        using var picker = new System.Windows.Forms.ColorDialog
        {
            AllowFullOpen = true,
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(58, 62, 54)
        };
        if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            var picked = picker.Color;
            SetSelection(TextElement.ForegroundProperty,
                new SolidColorBrush(Color.FromRgb(picked.R, picked.G, picked.B)));
        }
    }

    private void Commit()
    {
        if (string.IsNullOrWhiteSpace(NoteText)) return;
        _committing = true;
        _draftTimer.Stop();
        if (_draftEnabled)
        {
            try
            {
                if (File.Exists(_draftFile)) File.Delete(_draftFile);
                if (File.Exists(_rtfDraftFile)) File.Delete(_rtfDraftFile);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        DialogResult = true;
    }
}
