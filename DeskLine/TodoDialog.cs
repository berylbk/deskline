using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DeskLine;

/// <summary>
/// A todo card is one checklist: an optional title plus individually checked tasks.
/// Storage remains Markdown in DeskCard.Text, so existing cards.json is compatible.
/// </summary>
public sealed class TodoDialog : Window
{
    private sealed class Row
    {
        public required Grid Container { get; init; }
        public required CheckBox Done { get; init; }
        public required TextBox Task { get; init; }
    }

    private readonly TextBox _title;
    private readonly StackPanel _list;
    private readonly TextBlock _progress;
    private readonly ScrollViewer _scroller;
    private readonly List<Row> _rows = new();
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly bool _draftEnabled;
    private readonly string _draftFile;

    public string TodoText { get; private set; } = "";
    public string SelectedColor { get; private set; }


    public TodoDialog(string initial = "", bool legacyDone = false, string initialColor = "#FFF0AD")
    {
        Title = string.IsNullOrWhiteSpace(initial) ? "DeskLine · 新建待办清单" : "DeskLine · 编辑待办清单";
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/DeskLine.ico"));
        Width = 535;
        Height = 580;
        MinWidth = 440;
        MinHeight = 430;
        MaxHeight = SystemParameters.WorkArea.Height * 0.92;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Foreground = Solid("#43473E");
        FontFamily = new FontFamily("Microsoft YaHei UI");
        SelectedColor = NoteColors.Normalize(initialColor);
        Background = NoteColors.Paint(SelectedColor);
        ResizeMode = ResizeMode.CanResize;

        _draftEnabled = string.IsNullOrWhiteSpace(initial);
        _draftFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskLine", "Drafts", "todo.txt");
        if (_draftEnabled && File.Exists(_draftFile))
        {
            try { initial = File.ReadAllText(_draftFile); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        var shell = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var intro = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        intro.Children.Add(new TextBlock
        {
            Text = "☑ 一张便签，记录多项待办",
            FontSize = 20, FontWeight = FontWeights.SemiBold
        });
        intro.Children.Add(new TextBlock
        {
            Text = "每行一项；按 Enter 创建下一项，完成后单独勾选。",
            Foreground = Solid("#858574"), FontSize = 12,
            Margin = new Thickness(0, 6, 0, 0)
        });
        Grid.SetRow(intro, 0); shell.Children.Add(intro);

        var colors = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        colors.Children.Add(new TextBlock { Text = "纸张颜色", FontSize = 11,
            Foreground = Solid("#777A6C"), Margin = new Thickness(0, 0, 0, 4) });
        colors.Children.Add(NoteColors.CreatePicker(SelectedColor, hex =>
        {
            SelectedColor = hex;
            Background = NoteColors.Paint(hex);
        }));
        Grid.SetRow(colors, 1); shell.Children.Add(colors);

        var titleWrap = new StackPanel { Margin = new Thickness(0, 0, 0, 15) };
        titleWrap.Children.Add(new TextBlock { Text = "清单标题（可不填）", FontSize = 12,
            Foreground = Solid("#767669"), Margin = new Thickness(0, 0, 0, 6) });
        _title = new TextBox
        {
            Height = 38, FontSize = 14, Padding = new Thickness(10, 7, 10, 6),
            BorderThickness = new Thickness(1), BorderBrush = Solid("#DDD2AA"),
            Background = Solid("#FFFFF8"), Foreground = Solid("#43473E")
        };
        _title.TextChanged += (_, _) => MarkChanged();
        titleWrap.Children.Add(_title);
        Grid.SetRow(titleWrap, 2); shell.Children.Add(titleWrap);

        var middle = new Grid();
        middle.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        middle.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        middle.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _progress = new TextBlock { FontSize = 12, Foreground = Solid("#687C69"),
            Margin = new Thickness(0, 0, 0, 9) };
        Grid.SetRow(_progress, 0); middle.Children.Add(_progress);

        _list = new StackPanel();
        _scroller = new ScrollViewer { Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(_scroller, 1); middle.Children.Add(_scroller);

        var add = new Button
        {
            Content = "+ 添加一项", Height = 37, Padding = new Thickness(15, 0, 15, 0),
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Solid("#E5F2DE"), Foreground = Solid("#50684D"),
            BorderBrush = Solid("#C9D9C5"), Cursor = Cursors.Hand
        };
        add.Click += (_, _) => AddRow("", false, true);
        Grid.SetRow(add, 2); middle.Children.Add(add);
        Grid.SetRow(middle, 3); shell.Children.Add(middle);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 17, 0, 0) };
        footer.Children.Add(new TextBlock
        {
            Text = "Ctrl + Enter 保存 · 自动保存草稿",
            FontSize = 11, Foreground = Solid("#8C8775"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var save = new Button
        {
            Content = "保存整张清单", Height = 38, MinWidth = 130,
            Padding = new Thickness(12, 0, 12, 0),
            Background = Solid("#BCE1C1"), Foreground = Solid("#36583D"),
            BorderBrush = Solid("#A2CBA9"), FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand
        };
        save.Click += (_, _) => Commit();
        DockPanel.SetDock(save, Dock.Right); footer.Children.Add(save);
        Grid.SetRow(footer, 4); shell.Children.Add(footer);
        Content = shell;

        LoadInitial(initial, legacyDone);
        _draftTimer.Tick += (_, _) =>
        {
            _draftTimer.Stop();
            if (!_draftEnabled) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_draftFile)!);
                File.WriteAllText(_draftFile, Serialize());
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            { Commit(); e.Handled = true; }
        };
        Loaded += (_, _) =>
        {
            if (_rows.Count > 0) _rows[0].Task.Focus();
        };
        Closed += (_, _) => _draftTimer.Stop();
    }

    private static SolidColorBrush Solid(string hex)
        => new((Color)ColorConverter.ConvertFromString(hex));

    private void LoadInitial(string text, bool legacyDone)
    {
        var tasks = Checklist.Parse(text);
        if (tasks.Count > 0)
        {
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            var indices = new HashSet<int>(tasks.Select(t => t.Index));
            _title.Text = string.Join(" ", lines.Where((line, index) => !indices.Contains(index))
                .Where(line => !string.IsNullOrWhiteSpace(line))).Trim();
            foreach (var task in tasks) AddRow(task.Text, task.Done, false);
        }
        else if (!string.IsNullOrWhiteSpace(text))
        {
            // Legacy v0.4 card: plain text represented a single (or multiline) todo.
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
                if (!string.IsNullOrWhiteSpace(line)) AddRow(line.Trim(), legacyDone, false);
        }
        if (_rows.Count == 0) AddRow("", false, false);
        UpdateProgress();
    }

    private void AddRow(string text, bool completed, bool focus, int? insertAt = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(29) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

        var check = new CheckBox { IsChecked = completed, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, ToolTip = "完成 / 取消完成" };
        Grid.SetColumn(check, 0); grid.Children.Add(check);
        var input = new TextBox
        {
            Text = text, Height = 36, FontSize = 13, Padding = new Thickness(9, 7, 9, 6),
            BorderThickness = new Thickness(1), BorderBrush = Solid("#E3D8B5"),
            Background = Solid("#FFFFF9"), Foreground = Solid("#43473E"),
            ToolTip = "输入任务内容；按 Enter 添加下一条"
        };
        Grid.SetColumn(input, 1); grid.Children.Add(input);
        var remove = new Button
        {
            Content = "×", FontSize = 17, Width = 27, Height = 28,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Solid("#9A8E82"), ToolTip = "移除这一项", Cursor = Cursors.Hand
        };
        Grid.SetColumn(remove, 2); grid.Children.Add(remove);

        var row = new Row { Container = grid, Done = check, Task = input };
        int position = Math.Clamp(insertAt ?? _rows.Count, 0, _rows.Count);
        _rows.Insert(position, row);
        _list.Children.Insert(position, grid);
        remove.Click += (_, _) =>
        {
            _rows.Remove(row); _list.Children.Remove(grid);
            if (_rows.Count == 0) AddRow("", false, true);
            UpdateProgress(); MarkChanged();
        };
        check.Click += (_, _) => { UpdateProgress(); MarkChanged(); };
        input.TextChanged += (_, _) => { UpdateProgress(); MarkChanged(); };
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                AddRow("", false, true, _rows.IndexOf(row) + 1);
                e.Handled = true;
            }
        };
        UpdateProgress();
        MarkChanged();
        if (focus)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _scroller.ScrollToEnd(); input.Focus(); Keyboard.Focus(input);
            }), DispatcherPriority.Input);
        }
    }

    private void UpdateProgress()
    {
        if (_progress is null) return;
        var real = _rows.Where(r => !string.IsNullOrWhiteSpace(r.Task.Text)).ToList();
        _progress.Text = $"已完成 {real.Count(r => r.Done.IsChecked == true)} / {real.Count} 项";
    }

    private string Serialize()
    {
        var lines = new List<string>();
        string title = _title.Text.Trim().Replace("\r", " ").Replace("\n", " ");
        if (!string.IsNullOrWhiteSpace(title)) lines.Add(title);
        lines.AddRange(_rows.Where(r => !string.IsNullOrWhiteSpace(r.Task.Text)).Select(r =>
            (r.Done.IsChecked == true ? "- [x] " : "- [ ] ") +
            r.Task.Text.Trim().Replace("\r", " ").Replace("\n", " ")));
        return string.Join(Environment.NewLine, lines);
    }

    private void MarkChanged()
    {
        if (!_draftEnabled || _draftTimer is null) return;
        _draftTimer.Stop(); _draftTimer.Start();
    }

    private void Commit()
    {
        if (_rows.All(r => string.IsNullOrWhiteSpace(r.Task.Text)))
        {
            MessageBox.Show(this, "请至少填写一条待办事项。", "DeskLine", MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }
        TodoText = Serialize();
        _draftTimer.Stop();
        if (_draftEnabled)
        {
            try { if (File.Exists(_draftFile)) File.Delete(_draftFile); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        DialogResult = true;
    }
}
