using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DeskLine;

public partial class MainWindow : Window
{
    private const int HotkeyToggle = 9101;
    private const int HotkeyNote = 9102;
    private const int HotkeyPaste = 9103;
    private const int HotkeyPalette = 9104;
    private const int WmHotkey = 0x0312;
    private const int WmClipboardUpdate = 0x031D;
    private const uint ModAlt = 0x0001;
    private const uint ModCtrl = 0x0002;
    private const double NormalWindowHeight = 304;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint virtualKey);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private sealed class CardVisual
    {
        public required DeskCard Card { get; init; }
        public required Grid Root { get; init; }
        public required Border Paper { get; init; }
        public required TranslateTransform Translation { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required RotateTransform Rotation { get; init; }
        public required double BaseRotation { get; init; }
        public required double AnchorX { get; set; }
        public required double AnchorY { get; set; }
        public int Index { get; set; }
    }

    private readonly CardStore _store = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly HashSet<string> _queuedScreenshotPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _screenshotQueueLock = new();
    private readonly Dictionary<string, CardVisual> _visuals = new();
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private readonly DispatcherTimer _clipboardTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly HashSet<int> _registeredHotkeys = new();
    private readonly List<string> _visibleIds = new();
    private readonly HashSet<string> _seenIds = new();
    private HwndSource? _source;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _appTrayIcon;
    private System.Windows.Forms.ToolStripMenuItem? _clipboardMenu;
    private System.Windows.Forms.ToolStripMenuItem? _undoMenu;
    private ToolPaletteWindow? _palette;
    private bool _expanded = true;
    private bool _pinnedOpen;
    private bool _previewOpen;
    private bool _pinnedBeforePreview;
    private bool _skipClipboardUpdate;
    private double _expandedTop;
    private string? _hoveredId;
    private string? _selectedId;
    private string _status = "本地存储";
    private int _page;

    public MainWindow()
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Width = Math.Max(620, area.Width - 12);
        Left = area.Left + (area.Width - Width) / 2;
        _expandedTop = area.Top;
        Top = _expandedTop;

        SizeChanged += (_, _) => { UpdateRope(); LayoutCards(); };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (!_pinnedOpen && !_previewOpen && !IsMouseOver) SetExpanded(false);
        };
        _clipboardTimer.Tick += (_, _) =>
        {
            _clipboardTimer.Stop();
            if (_store.Settings.AutoCaptureClipboard) CaptureClipboard(automatic: true);
        };

        SourceInitialized += SetupNativeIntegration;
        Loaded += (_, _) =>
        {
            RenderCards();
            UpdateRope();
            StartWatchers();
            SetupTray();
            SetupPalette();
            // First launch shows the rope long enough for the user to discover it.
            _collapseTimer.Interval = TimeSpan.FromSeconds(6);
            _collapseTimer.Start();
        };
        Closed += Cleanup;
    }

    private void SetupPalette()
    {
        _palette = new ToolPaletteWindow(
            () => { SetExpanded(true); NewNote(); },
            () => { SetExpanded(true); NewText(todo: true); },
            () => { SetExpanded(true); AddImage_Click(this, new RoutedEventArgs()); },
            () => { SetExpanded(true); CaptureClipboard(automatic: false); },
            () => Pin_Click(this, new RoutedEventArgs()),
            (x, y, collapsed, hidden) =>
            {
                _store.Settings.PaletteLeft = x;
                _store.Settings.PaletteTop = y;
                _store.Settings.PaletteCollapsed = collapsed;
                _store.Settings.PaletteHidden = hidden;
                _store.SaveSettings();
            });
        _palette.InitializePosition(
            _store.Settings.PaletteLeft, _store.Settings.PaletteTop,
            _store.Settings.PaletteCollapsed, _store.Settings.PaletteHidden);
        _palette.UpdatePinState(_pinnedOpen);
        if (!_store.Settings.PaletteHidden) _palette.ShowPalette();
    }

    private void SetupTray()
    {
        // The redundant bottom action/status bar has been removed.  Secondary
        // operations belong in the Windows notification-area menu instead.
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("显示晾衣绳  (Ctrl+Alt+T)", null, (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        { _pinnedOpen = true; SetExpanded(true); UpdateChrome(); })));
        menu.Items.Add("显示 / 隐藏工具条  (Ctrl+Alt+B)", null, (_, _) => Dispatcher.BeginInvoke(
            new Action(() => _palette?.ToggleVisibility())));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("新建便签", null, (_, _) => Dispatcher.BeginInvoke(new Action(NewNote)));
        menu.Items.Add("新建待办清单", null, (_, _) => Dispatcher.BeginInvoke(new Action(() => NewText(todo: true))));
        menu.Items.Add("导入图片", null, (_, _) => Dispatcher.BeginInvoke(new Action(() => AddImage_Click(this, new RoutedEventArgs()))));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _clipboardMenu = new System.Windows.Forms.ToolStripMenuItem("自动收集剪贴板图片");
        _clipboardMenu.Click += (_, _) => Dispatcher.BeginInvoke(new Action(() => ClipboardToggle_Click(this, new RoutedEventArgs())));
        menu.Items.Add(_clipboardMenu);
        menu.Items.Add("选择截图监听目录…", null, (_, _) => Dispatcher.BeginInvoke(new Action(() => Folder_Click(this, new RoutedEventArgs()))));
        _undoMenu = new System.Windows.Forms.ToolStripMenuItem("撤销上次取下");
        _undoMenu.Click += (_, _) => Dispatcher.BeginInvoke(new Action(() => Undo_Click(this, new RoutedEventArgs())));
        menu.Items.Add(_undoMenu);
        menu.Items.Add("清理重复截图（可撤销）", null, (_, _) => Dispatcher.BeginInvoke(new Action(CleanupDuplicateImages)));
        menu.Items.Add("打开本地数据目录", null, (_, _) => Dispatcher.BeginInvoke(new Action(() => OpenData_Click(this, new RoutedEventArgs()))));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出 DeskLine", null, (_, _) => Dispatcher.BeginInvoke(new Action(Close)));
        menu.Opening += (_, _) =>
        {
            if (_clipboardMenu is not null) _clipboardMenu.Checked = _store.Settings.AutoCaptureClipboard;
            if (_undoMenu is not null) _undoMenu.Enabled = _store.Deleted.Count > 0;
        };
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path))
                _appTrayIcon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        }
        catch (Exception) { /* Keep tray usable if icon extraction fails. */ }
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "DeskLine · 桌面晾衣绳",
            Icon = _appTrayIcon ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        { _pinnedOpen = true; SetExpanded(true); UpdateChrome(); }));
        UpdateChrome();
    }

    private void SetupNativeIntegration(object? sender, EventArgs args)
    {
        _source = (HwndSource)PresentationSource.FromVisual(this)!;
        _source.AddHook(WndProc);
        IntPtr hwnd = _source.Handle;
        AddClipboardFormatListener(hwnd);
        Register(hwnd, HotkeyToggle, Key.T);
        Register(hwnd, HotkeyNote, Key.N);
        Register(hwnd, HotkeyPaste, Key.V);
        Register(hwnd, HotkeyPalette, Key.B);
    }

    private void Register(IntPtr hwnd, int id, Key key)
    {
        if (RegisterHotKey(hwnd, id, ModAlt | ModCtrl, (uint)KeyInterop.VirtualKeyFromKey(key)))
            _registeredHotkeys.Add(id);
    }

    private void Cleanup(object? sender, EventArgs args)
    {
        _collapseTimer.Stop();
        _clipboardTimer.Stop();
        _palette?.Close();
        _palette = null;
        if (_trayIcon is not null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
        _appTrayIcon?.Dispose();
        _appTrayIcon = null;
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
        if (_source is null) return;
        foreach (int id in _registeredHotkeys) UnregisterHotKey(_source.Handle, id);
        RemoveClipboardFormatListener(_source.Handle);
        _source.RemoveHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmClipboardUpdate)
        {
            if (_skipClipboardUpdate) _skipClipboardUpdate = false;
            else if (_store.Settings.AutoCaptureClipboard)
            {
                _clipboardTimer.Stop();
                _clipboardTimer.Start();
            }
        }
        else if (message == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyToggle)
            {
                if (_previewOpen) ClosePreview();
                else { _pinnedOpen = !_expanded; SetExpanded(!_expanded); UpdateChrome(); }
                handled = true;
            }
            else if (id == HotkeyNote)
            {
                SetExpanded(true); NewNote(); handled = true;
            }
            else if (id == HotkeyPaste)
            {
                SetExpanded(true); CaptureClipboard(automatic: false); handled = true;
            }
            else if (id == HotkeyPalette)
            {
                _palette?.ToggleVisibility(); handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void SetExpanded(bool open)
    {
        if (_previewOpen && !open) return;
        if (_expanded == open) return;
        _expanded = open;
        double from = Top;
        double to = open ? _expandedTop : _expandedTop - Height + PullHandle.Height;
        BeginAnimation(TopProperty, null);
        Top = to;
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(open ? 340 : 220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        BeginAnimation(TopProperty, animation);
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _collapseTimer.Stop();
        _collapseTimer.Interval = TimeSpan.FromMilliseconds(900);
        SetExpanded(true);
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoveredId = null;
        ApplyPeeking();
        if (_pinnedOpen || _previewOpen) return;
        _collapseTimer.Stop(); _collapseTimer.Start();
    }

    private static Brush Brush(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;
    private static BitmapSource LoadImage(string path, int decodeWidth = 340)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (decodeWidth > 0) bitmap.DecodePixelWidth = decodeWidth;
        bitmap.EndInit(); bitmap.Freeze();
        return bitmap;
    }

    private static TextBlock Label(string text, string color, double fontSize = 11)
        => new() { Text = text, Foreground = Brush(color), FontSize = fontSize,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center };

    private static Button SmallIconButton(string glyph, string tip)
    {
        var b = new Button
        {
            Content = glyph, ToolTip = tip, Width = 22, Height = 22,
            Cursor = Cursors.Hand, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = Brush("#768181"),
            FontSize = 12, Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top
        };
        return b;
    }

    private IEnumerable<DeskCard> SortedCards()
        => _store.Cards.OrderByDescending(c => c.IsPinned).ThenByDescending(c => c.CreatedAt);

    private int PageCount => Math.Max(1, (int)Math.Ceiling(_store.Cards.Count / (double)ClotheslineLayout.CardsPerPage));

    private void RenderCards()
    {
        if (CardCanvas is null) return;
        if (_previewOpen) ClosePreview();
        _hoveredId = null;
        _page = Math.Clamp(_page, 0, PageCount - 1);
        CardCanvas.Children.Clear();
        _visuals.Clear(); _visibleIds.Clear();
        var cards = SortedCards().Skip(_page * ClotheslineLayout.CardsPerPage)
            .Take(ClotheslineLayout.CardsPerPage).ToList();
        for (int index = 0; index < cards.Count; index++)
        {
            var item = CreateCard(cards[index], index);
            _visuals.Add(cards[index].Id, item);
            _visibleIds.Add(cards[index].Id);
            CardCanvas.Children.Add(item.Root);
        }
        CardCanvas.Children.Add(CreateAddCard());
        LayoutCards();
        foreach (string id in _visibleIds)
        {
            if (!_seenIds.Add(id)) continue;
            var entry = _visuals[id];
            entry.Root.Opacity = 0;
            entry.Translation.Y = -32;
            entry.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)));
            AnimateDouble(entry.Translation, TranslateTransform.YProperty, 0, 480);
        }
        EmptyState.Visibility = _store.Cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateChrome();
    }

    private void UpdateRope()
    {
        if (Clothesline is null) return;
        double width = ActualWidth > 50 ? ActualWidth : Width;
        double left = ClotheslineLayout.EdgeInset;
        double right = Math.Max(left + 1, width - ClotheslineLayout.EdgeInset);
        // This cubic Bezier has the same midpoint sag as our quadratic ropeY formula.
        var figure = new PathFigure { StartPoint = new Point(left, ClotheslineLayout.RopeTop) };
        double sag = ClotheslineLayout.Sag(width);
        figure.Segments.Add(new BezierSegment(
            new Point(left + (right - left) / 3, ClotheslineLayout.RopeTop + sag * 4 / 3),
            new Point(left + 2 * (right - left) / 3, ClotheslineLayout.RopeTop + sag * 4 / 3),
            new Point(right, ClotheslineLayout.RopeTop), true));
        // Rope calculations for card anchors intentionally use the full window width.
        var geometry = new PathGeometry(new[] { figure });
        Clothesline.Data = geometry;
        RopeShadow.Data = geometry;
        RopeHighlight.Data = geometry;
        RopeShadow.RenderTransform = new TranslateTransform(0, 1.1);
        RopeHighlight.RenderTransform = new TranslateTransform(0, -0.7);
    }

    private Grid? _addVisual;
    private TranslateTransform? _addShift;

    private void LayoutCards()
    {
        if (CardCanvas is null) return;
        double width = ActualWidth > 50 ? ActualWidth : Width;
        int count = _visibleIds.Count + 1;
        for (int i = 0; i < _visibleIds.Count; i++)
        {
            CardVisual visual = _visuals[_visibleIds[i]];
            double x = ClotheslineLayout.AnchorX(i, count, width);
            double y = ClotheslineLayout.RopeY(x, width);
            visual.AnchorX = x;
            visual.AnchorY = y;
            Canvas.SetLeft(visual.Root, x - visual.Root.Width / 2);
            Canvas.SetTop(visual.Root, y - 13);
        }
        if (_addVisual is not null)
        {
            double x = ClotheslineLayout.AnchorX(count - 1, count, width);
            Canvas.SetLeft(_addVisual, x - _addVisual.Width / 2);
            Canvas.SetTop(_addVisual, ClotheslineLayout.RopeY(x, width) - 13);
        }
    }

    private static (TransformGroup Group, ScaleTransform Scale, RotateTransform Rotation, TranslateTransform Translation)
        CreateMotion(double baseRotation)
    {
        var scale = new ScaleTransform(1, 1);
        var rotation = new RotateTransform(baseRotation);
        var translation = new TranslateTransform();
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(rotation);
        group.Children.Add(translation);
        return (group, scale, rotation, translation);
    }

    private static void AddPeg(Grid root)
    {
        // SunMemo PeggedView uses a slim aluminium peg; this is a native WPF rendering.
        var peg = new Border
        {
            Width = 10, Height = 27, CornerRadius = new CornerRadius(3.5),
            Background = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#B1B9BB"),
                (Color)ColorConverter.ConvertFromString("#F0F4F3"), 0),
            BorderBrush = Brush("#889496"), BorderThickness = new Thickness(0.7),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 0, 0), IsHitTestVisible = false
        };
        peg.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 4, ShadowDepth = 2, Opacity = 0.28 };
        root.Children.Add(peg);
        var slot = new Border
        {
            Width = 6, Height = 2, Background = Brush("#738284"),
            CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0),
            IsHitTestVisible = false
        };
        root.Children.Add(slot);
    }

    private CardVisual CreateCard(DeskCard card, int index)
    {
        bool photo = card.Kind == "image";
        double width = photo ? 158 : 220;
        double height = photo ? 170 : 150;
        double baseRotation = (index % 5 - 2) * 0.65;
        var root = new Grid { Width = width + 18, Height = height + 50,
            Cursor = Cursors.Hand, ToolTip = photo ? "点击拉绳预览 · 拖拽图片到其他软件" : "点击拉绳展开 · 可直接勾选待办" };
        var motion = CreateMotion(baseRotation);
        root.RenderTransform = motion.Group;
        root.RenderTransformOrigin = new Point(0.5, 0.065);

        var paper = new Border
        {
            Width = width, Height = height,
            CornerRadius = new CornerRadius(photo ? 10 : 13),
            Background = Brush(photo ? "#FFFEF9" : NoteColors.Resolve(card)),
            BorderBrush = Brush(photo ? "#D9DEDA" : "#D7D7C9"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 19, 0, 0)
        };
        paper.Effect = new DropShadowEffect { Color = Colors.Black, Opacity = 0.24, BlurRadius = 14, ShadowDepth = 5 };
        root.Children.Add(paper);

        var body = new Grid { Margin = new Thickness(photo ? 6 : 11) };
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        paper.Child = body;

        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(Label(photo ? "▧ 截图" : card.Kind == "todo" ? "☑ 待办" : "✦ 灵感", "#77827A", 10));
        var pin = SmallIconButton(card.IsPinned ? "◆" : "◇", "置顶或取消置顶");
        pin.Click += (_, e) => { e.Handled = true; _store.TogglePinned(card); RenderCards(); };
        Grid.SetColumn(pin, 1); title.Children.Add(pin);
        var remove = SmallIconButton("×", "取下并归档（可以撤销）");
        remove.Click += (_, e) => { e.Handled = true; DeleteCard(card); };
        Grid.SetColumn(remove, 2); title.Children.Add(remove);
        Grid.SetRow(title, 0); body.Children.Add(title);

        if (photo)
        {
            var imageFrame = new Border { Background = Brush("#E8EEEC"), CornerRadius = new CornerRadius(5),
                ClipToBounds = true, Margin = new Thickness(0, 0, 0, 4) };
            try { imageFrame.Child = new Image { Source = LoadImage(card.ImagePath), Stretch = Stretch.UniformToFill }; }
            catch (Exception) { imageFrame.Child = Label("找不到图片", "#AD6A6B"); }
            Point dragStart = default;
            bool dragged = false;
            imageFrame.PreviewMouseLeftButtonDown += (_, e) => { dragStart = e.GetPosition(imageFrame); dragged = false; };
            imageFrame.PreviewMouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || !File.Exists(card.ImagePath)) return;
                Point here = e.GetPosition(imageFrame);
                if (Math.Abs(here.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(here.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                dragged = true;
                DragDrop.DoDragDrop(imageFrame,
                    new DataObject(DataFormats.FileDrop, new[] { card.ImagePath }), DragDropEffects.Copy);
            };
            imageFrame.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!dragged) OpenSuspendedPreview(card);
            };
            Grid.SetRow(imageFrame, 1); body.Children.Add(imageFrame);
        }
        else
        {
            var textHolder = MakeMemoBody(card, maxItems: int.MaxValue, large: false);
            Grid.SetRow(textHolder, 1); body.Children.Add(textHolder);
        }
        var progress = Checklist.Progress(card.Text);
        string footer = photo ? "拖动分享 · 点击放大"
            : progress.Total > 0 ? $"{progress.Done}/{progress.Total} 已完成"
            : card.Kind == "todo" ? (card.IsDone ? "✓ 已完成" : "○ 待完成")
            : card.CreatedAt.ToString("MM/dd  HH:mm");
        var bottom = Label(footer, "#828B80", 9.5);
        Grid.SetRow(bottom, 2); body.Children.Add(bottom);
        AddPeg(root);

        root.MouseEnter += (_, _) => { _hoveredId = card.Id; ApplyPeeking(); };
        root.MouseLeave += (_, _) =>
        {
            if (_hoveredId == card.Id) { _hoveredId = null; ApplyPeeking(); }
        };
        root.MouseLeftButtonUp += (_, e) =>
        {
            // Checkbox visuals often report an inner Border as OriginalSource.
            // Do not interpret a task toggle as a request to open the card.
            if (e.Handled || (e.OriginalSource is DependencyObject source &&
                InsideInteractiveControl(source, root))) return;
            OpenSuspendedPreview(card);
            e.Handled = true;
        };
        root.MouseRightButtonUp += (_, e) =>
        {
            var menu = new ContextMenu();
            var open = new MenuItem { Header = "拉绳展开" };
            open.Click += (_, _) => OpenSuspendedPreview(card);
            menu.Items.Add(open);
            if (!photo)
            {
                var edit = new MenuItem { Header = card.Kind == "todo" ? "编辑待办清单" : "编辑便签" };
                edit.Click += (_, _) => EditText(card);
                menu.Items.Add(edit);
                menu.Items.Add(BuildColorSubmenu(card));
            }
            var erase = new MenuItem { Header = "取下归档" };
            erase.Click += (_, _) => DeleteCard(card);
            menu.Items.Add(erase);
            menu.IsOpen = true; e.Handled = true;
        };
        return new CardVisual
        {
            Card = card, Root = root, Paper = paper, Translation = motion.Translation,
            Rotation = motion.Rotation, Scale = motion.Scale, BaseRotation = baseRotation,
            AnchorX = 0, AnchorY = 0, Index = index
        };
    }

    private MenuItem BuildColorSubmenu(DeskCard card)
    {
        var menu = new MenuItem { Header = "更换便签颜色" };
        foreach (var (name, hex) in NoteColors.Palette)
        {
            var choice = new MenuItem
            {
                Header = name,
                IsCheckable = true,
                IsChecked = NoteColors.Resolve(card) == hex,
                Icon = new Border { Width = 15, Height = 15,
                    CornerRadius = new CornerRadius(4), Background = Brush(hex),
                    BorderBrush = Brush("#B8B6AC"), BorderThickness = new Thickness(1) }
            };
            string picked = hex;
            choice.Click += (_, _) => ChangeCardColor(card, picked);
            menu.Items.Add(choice);
        }
        return menu;
    }

    private void ChangeCardColor(DeskCard card, string hex)
    {
        try
        {
            _store.UpdateColor(card, hex);
            RefreshCardAndPreview(card);
        }
        catch (Exception ex) { Error("更换颜色失败", ex); }
    }

    private static bool InsideInteractiveControl(DependencyObject target, DependencyObject boundary)
    {
        DependencyObject? current = target;
        while (current is not null && !ReferenceEquals(current, boundary))
        {
            if (current is ButtonBase or TextBox or Thumb or ScrollBar) return true;
            current = current is Visual visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private FrameworkElement MakeMemoBody(DeskCard card, int maxItems, bool large)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        var checklist = Checklist.Parse(card.Text);
        if (card.Kind == "todo" && checklist.Count > 0)
        {
            string[] lines = card.Text.Replace("\r\n", "\n").Split('\n');
            int rows = 0;
            for (int i = 0; i < lines.Length && rows < maxItems; i++)
            {
                var item = checklist.FirstOrDefault(x => x.Index == i);
                if (checklist.Any(x => x.Index == i))
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal,
                        Margin = new Thickness(0, 0, 0, large ? 9 : 4) };
                    var check = new CheckBox { IsChecked = item.Done, Margin = new Thickness(0, 2, 7, 0),
                        VerticalAlignment = VerticalAlignment.Top, ToolTip = "直接标记完成" };
                    int captured = i;
                    check.Click += (_, e) =>
                    {
                        e.Handled = true;
                        try { _store.ToggleChecklist(card, captured);
                            Dispatcher.BeginInvoke(new Action(() => RefreshCardAndPreview(card))); }
                        catch (Exception ex) { Error("更新待办失败", ex); }
                    };
                    row.Children.Add(check);
                    var label = new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap,
                        TextTrimming = large ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                        Foreground = Brush(item.Done ? "#7C8F7A" : "#41473F"),
                        FontSize = large ? 15 : 11.5,
                        TextDecorations = item.Done ? TextDecorations.Strikethrough : null,
                        Width = large ? 365 : 138 };
                    if (!large) label.TextWrapping = TextWrapping.NoWrap;
                    row.Children.Add(label);
                    stack.Children.Add(row);
                    rows++;
                }
                else if (!string.IsNullOrWhiteSpace(lines[i]))
                {
                    var label = new TextBlock { Text = lines[i], TextWrapping = TextWrapping.Wrap,
                        Foreground = Brush("#484D47"), FontSize = large ? 15 : 11.5,
                        TextTrimming = large ? TextTrimming.None : TextTrimming.CharacterEllipsis };
                    stack.Children.Add(label); rows++;
                }
            }
        }
        else if (card.Kind == "todo")
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var check = new CheckBox { IsChecked = card.IsDone, Margin = new Thickness(0, 3, 8, 0),
                VerticalAlignment = VerticalAlignment.Top, ToolTip = "点击完成或恢复待办" };
            check.Click += (_, e) =>
            {
                e.Handled = true;
                try { _store.ToggleDone(card);
                    Dispatcher.BeginInvoke(new Action(() => RefreshCardAndPreview(card))); }
                catch (Exception ex) { Error("待办更新失败", ex); }
            };
            row.Children.Add(check);
            row.Children.Add(new TextBlock { Text = card.Text, Width = large ? 365 : 138,
                Foreground = Brush("#41483E"), FontSize = large ? 15 : 12,
                TextWrapping = TextWrapping.Wrap,
                TextDecorations = card.IsDone ? TextDecorations.Strikethrough : null });
            stack.Children.Add(row);
        }
        else
        {
            stack.Children.Add(RichNoteCodec.CreatePreview(card.Text, card.RichTextRtf, large));
        }
        // Both the hanging card and the large hero view must scroll, not clip.
        // Keeping text unconstrained in height allows WPF to compute the true
        // scroll extent; a former MaxHeight=92 prevented any scrollbar from showing.
        return new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Padding = new Thickness(0, 0, 2, 0),
            Focusable = false
        };
    }

    private Grid CreateAddCard()
    {
        var root = new Grid { Width = 220, Height = 207, Cursor = Cursors.Hand };
        var border = new Border
        {
            Width = 200, Height = 150, Margin = new Thickness(0, 19, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(13), Background = Brush("#55FFFFFF"),
            BorderBrush = Brush("#AA899C9A"), BorderThickness = new Thickness(1.2)
        };
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new TextBlock { Text = "+", FontSize = 34, Foreground = Brush("#678A81"),
            HorizontalAlignment = HorizontalAlignment.Center });
        content.Children.Add(new TextBlock { Text = "挂上一条新想法", FontSize = 12,
            FontWeight = FontWeights.SemiBold, Foreground = Brush("#536A62"),
            HorizontalAlignment = HorizontalAlignment.Center });
        content.Children.Add(new TextBlock { Text = "Ctrl + Alt + N", FontSize = 10,
            Foreground = Brush("#7D9690"), HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 5, 0, 0) });
        border.Child = content;
        border.Effect = new DropShadowEffect { Color = Colors.Black, Opacity = 0.11, BlurRadius = 10, ShadowDepth = 3 };
        root.Children.Add(border);
        AddPeg(root);
        _addShift = new TranslateTransform();
        root.RenderTransform = _addShift;
        root.MouseLeftButtonUp += (_, e) => { NewNote(); e.Handled = true; };
        root.MouseEnter += (_, _) =>
        {
            _hoveredId = null; ApplyPeeking();
            border.Background = Brush("#C8FFFFFF");
        };
        root.MouseLeave += (_, _) => border.Background = Brush("#55FFFFFF");
        _addVisual = root;
        return root;
    }

    private static void AnimateDouble(Animatable target, DependencyProperty property, double destination, int milliseconds = 220)
    {
        target.BeginAnimation(property, new DoubleAnimation(destination, TimeSpan.FromMilliseconds(milliseconds))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.HoldEnd });
    }

    private void ApplyPeeking()
    {
        int hoverIndex = _hoveredId is not null ? _visibleIds.IndexOf(_hoveredId) : -1;
        foreach (string id in _visibleIds)
        {
            CardVisual item = _visuals[id];
            bool hovering = item.Index == hoverIndex;
            double x = ClotheslineLayout.FanOffset(item.Index, hoverIndex);
            double tilt = ClotheslineLayout.FanRotation(item.Index, hoverIndex);
            AnimateDouble(item.Translation, TranslateTransform.XProperty, x);
            AnimateDouble(item.Translation, TranslateTransform.YProperty, hovering ? -7 : 0);
            AnimateDouble(item.Scale, ScaleTransform.ScaleXProperty, hovering ? 1.045 : 1);
            AnimateDouble(item.Scale, ScaleTransform.ScaleYProperty, hovering ? 1.045 : 1);
            AnimateDouble(item.Rotation, RotateTransform.AngleProperty,
                hoverIndex < 0 ? item.BaseRotation : tilt);
            Panel.SetZIndex(item.Root, hovering ? 80 : hoverIndex < 0 ? item.Index :
                45 - Math.Abs(item.Index - hoverIndex));
        }
        if (_addShift is not null)
        {
            double shift = hoverIndex < 0 ? 0 :
                26 * Math.Exp(-0.68 * Math.Max(0, _visibleIds.Count - hoverIndex - 1));
            AnimateDouble(_addShift, TranslateTransform.XProperty, shift);
        }
    }

    private void RefreshCardAndPreview(DeskCard card)
    {
        bool reopen = _selectedId == card.Id && _previewOpen;
        if (reopen) ClosePreview();
        RenderCards();
        if (reopen) OpenSuspendedPreview(card);
    }

    private void DeleteCard(DeskCard card)
    {
        try
        {
            if (_previewOpen) ClosePreview();
            _store.Delete(card);
            SetStatus("已取下归档 · 可以撤销");
            RenderCards();
        }
        catch (Exception ex) { Error("归档失败", ex); }
    }

    private void OpenSuspendedPreview(DeskCard card)
    {
        if (!_visuals.TryGetValue(card.Id, out CardVisual? item)) return;
        if (_previewOpen) ClosePreview();
        SetExpanded(true);
        _pinnedBeforePreview = _pinnedOpen;
        _pinnedOpen = true;
        _previewOpen = true;
        _selectedId = card.Id;
        _collapseTimer.Stop();
        Height = Math.Max(560, Math.Min(760, SystemParameters.WorkArea.Height - 20));
        PreviewLayer.Width = Width;
        PreviewLayer.Height = Height;
        PreviewLayer.Children.Clear();
        PreviewLayer.Visibility = Visibility.Visible;
        item.Paper.Opacity = 0.10; // The peg stays fixed on the rope.

        double popupWidth = Math.Min(card.Kind == "image" ? 560 : 485, Width - 90);
        double popupHeight = Math.Min(card.Kind == "image" ? 435 : 360, Height - 260);
        double popupX = (Width - popupWidth) / 2;
        double popupY = Math.Clamp((Height - popupHeight) / 2 + 40, 200, Height - popupHeight - 22);
        double endX = popupX + popupWidth / 2;

        // A two-tone curved cord joins the original peg to the metal ring on the hero card.
        foreach (var spec in new[] { (Color: "#77807B", Width: 2.0), (Color: "#F7F2E1", Width: 0.75) })
        {
            var strand = new System.Windows.Shapes.Path
            {
                Stroke = Brush(spec.Color), StrokeThickness = spec.Width,
                Opacity = 0.94, IsHitTestVisible = false
            };
            var rope = new PathFigure { StartPoint = new Point(item.AnchorX, item.AnchorY + 8) };
            rope.Segments.Add(new BezierSegment(
                new Point(item.AnchorX - 6, item.AnchorY + 95),
                new Point(endX + (endX > item.AnchorX ? 26 : -26), popupY - 58),
                new Point(endX, popupY), true));
            strand.Data = new PathGeometry(new[] { rope });
            PreviewLayer.Children.Add(strand);
        }

        var popup = new Border
        {
            Width = popupWidth, Height = popupHeight,
            CornerRadius = new CornerRadius(16),
            Background = Brush(card.Kind == "image" ? "#FFFEFA" : NoteColors.Resolve(card)),
            BorderBrush = Brush("#DDCEAA"), BorderThickness = new Thickness(1),
            RenderTransform = new TranslateTransform(0, -28), Opacity = 0
        };
        popup.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 29, Opacity = 0.29, ShadowDepth = 12 };
        Canvas.SetLeft(popup, popupX); Canvas.SetTop(popup, popupY);
        PreviewLayer.Children.Add(popup);

        var layout = new Grid { Margin = new Thickness(22, 16, 22, 16) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(39) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(41) });
        popup.Child = layout;

        var header = new DockPanel { LastChildFill = false };
        var title = Label(card.Kind == "image" ? "▧ 截图预览" : card.Kind == "todo" ? "☑ 待办详情" : "✦ 灵感便签", "#635F4C", 14);
        title.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(title, Dock.Left); header.Children.Add(title);
        var close = HeroAction("× 关闭", ClosePreview);
        DockPanel.SetDock(close, Dock.Right); header.Children.Add(close);
        if (card.Kind != "image")
        {
            var colorMenu = new ContextMenu();
            foreach (var (name, hex) in NoteColors.Palette)
            {
                var colorItem = new MenuItem
                {
                    Header = name,
                    IsCheckable = true,
                    IsChecked = NoteColors.Resolve(card) == hex,
                    Icon = new Border { Width = 15, Height = 15,
                        Background = Brush(hex), CornerRadius = new CornerRadius(4) }
                };
                string chosen = hex;
                colorItem.Click += (_, _) => ChangeCardColor(card, chosen);
                colorMenu.Items.Add(colorItem);
            }
            Button? colorButton = null;
            colorButton = HeroAction("换色", () =>
            {
                colorMenu.PlacementTarget = colorButton;
                colorMenu.IsOpen = true;
            });
            colorButton.ContextMenu = colorMenu;
            DockPanel.SetDock(colorButton, Dock.Right); header.Children.Add(colorButton);
        }
        Grid.SetRow(header, 0); layout.Children.Add(header);

        if (card.Kind == "image")
        {
            var imageFrame = new Border { Background = Brush("#E8EEEA"),
                CornerRadius = new CornerRadius(8), ClipToBounds = true };
            try { imageFrame.Child = new Image { Source = LoadImage(card.ImagePath, 1200), Stretch = Stretch.Uniform }; }
            catch (Exception) { imageFrame.Child = Label("图片文件已丢失", "#9D5A5A"); }
            Grid.SetRow(imageFrame, 1); layout.Children.Add(imageFrame);
        }
        else
        {
            var content = MakeMemoBody(card, maxItems: int.MaxValue, large: true);
            Grid.SetRow(content, 1); layout.Children.Add(content);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom };
        actions.Children.Add(HeroAction("复制", () =>
        {
            try
            {
                if (card.Kind == "image") CopyImage(card);
                else Clipboard.SetText(card.Text);
                SetStatus("内容已复制");
            }
            catch (Exception ex) { Error("复制失败", ex); }
        }));
        if (card.Kind != "image")
            actions.Children.Add(HeroAction(card.Kind == "todo" ? "+ 添加 / 编辑事项" : "编辑", () =>
            { ClosePreview(); EditText(card); }));
        actions.Children.Add(HeroAction("取下归档", () => DeleteCard(card)));
        Grid.SetRow(actions, 2); layout.Children.Add(actions);

        var ring = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12,
            Stroke = Brush("#9DABA8"), StrokeThickness = 2,
            Fill = Brush("#F7EFE0"), IsHitTestVisible = false };
        Canvas.SetLeft(ring, endX - 6); Canvas.SetTop(ring, popupY - 6);
        PreviewLayer.Children.Add(ring);

        AnimateDouble((TranslateTransform)popup.RenderTransform,
            TranslateTransform.YProperty, 0, 330);
        popup.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
    }

    private static Button HeroAction(string title, Action action)
    {
        var button = new Button
        {
            Content = title, Height = 30, Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(5, 0, 0, 0), Cursor = Cursors.Hand,
            Background = Brush("#FFFEF6"), Foreground = Brush("#615F54"),
            BorderBrush = Brush("#DCD6BB"), BorderThickness = new Thickness(1)
        };
        button.Click += (_, e) => { e.Handled = true; action(); };
        return button;
    }

    private void ClosePreview()
    {
        if (!_previewOpen) return;
        if (_selectedId is not null && _visuals.TryGetValue(_selectedId, out CardVisual? item))
            item.Paper.Opacity = 1;
        _selectedId = null;
        PreviewLayer.Children.Clear();
        PreviewLayer.Visibility = Visibility.Collapsed;
        _previewOpen = false;
        _pinnedOpen = _pinnedBeforePreview;
        Height = NormalWindowHeight;
        if (!_pinnedOpen && !IsMouseOver)
        { _collapseTimer.Stop(); _collapseTimer.Start(); }
        UpdateChrome();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _previewOpen) { ClosePreview(); e.Handled = true; }
    }

    private void PreviewLayer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == PreviewLayer) ClosePreview();
    }

    private void EditText(DeskCard card)
    {
        if (card.Kind == "todo")
        {
            var checklist = new TodoDialog(card.Text, card.IsDone, NoteColors.Resolve(card)) { Owner = this };
            if (checklist.ShowDialog() == true)
            {
                try { _store.UpdateText(card, checklist.TodoText, checklist.SelectedColor); RenderCards(); }
                catch (Exception ex) { Error("保存待办清单失败", ex); }
            }
            return;
        }
        var dialog = new NoteDialog(false, card.Text, NoteColors.Resolve(card), card.RichTextRtf) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            try { _store.UpdateText(card, dialog.NoteText, dialog.SelectedColor, dialog.RichTextRtf); RenderCards(); }
            catch (Exception ex) { Error("保存失败", ex); }
        }
    }

    private void NewNote_Click(object sender, RoutedEventArgs e) => NewText(todo: false);
    private void NewTodo_Click(object sender, RoutedEventArgs e) => NewText(todo: true);
    private void NewNote() => NewText(todo: false);

    private void NewText(bool todo)
    {
        SetExpanded(true);
        if (todo)
        {
            var checklist = new TodoDialog() { Owner = this };
            if (checklist.ShowDialog() == true)
            {
                try { _store.AddText(checklist.TodoText, true, checklist.SelectedColor); _page = 0; RenderCards(); SetStatus("已挂上新的待办清单"); }
                catch (Exception ex) { Error("创建清单失败", ex); }
            }
            return;
        }
        var dialog = new NoteDialog(false) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            try { _store.AddText(dialog.NoteText, false, dialog.SelectedColor, dialog.RichTextRtf); _page = 0; RenderCards(); SetStatus("已挂上新的便签"); }
            catch (Exception ex) { Error("创建失败", ex); }
        }
    }

    private void AddImage_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp", Multiselect = true, Title = "添加图片到 DeskLine" };
        if (picker.ShowDialog() == true) AddFiles(picker.FileNames);
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        int count = 0;
        foreach (string path in paths)
        {
            try { if (_store.AddImage(path)) count++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("部分图片读取失败：" + ex.Message); }
        }
        if (count > 0)
        {
            _page = 0; RenderCards(); SetStatus($"成功挂载 {count} 张图片"); SetExpanded(true);
        }
        else SetStatus("没有新增图片（可能已存在或格式不支持）");
    }

    private void PasteImage_Click(object sender, RoutedEventArgs e) => CaptureClipboard(automatic: false);

    private void CaptureClipboard(bool automatic)
    {
        try
        {
            if (!Clipboard.ContainsImage())
            {
                if (!automatic) SetStatus("剪贴板没有图片：可先按 Win + Shift + S 截图");
                return;
            }
            var bitmap = Clipboard.GetImage();
            if (bitmap is null) return;
            if (_store.AddClipboardImage(bitmap))
            {
                _page = 0; RenderCards(); SetStatus("已自动收集新的剪贴板截图");
                SetExpanded(true);
            }
            else if (!automatic) SetStatus("这张截图已经挂在晾衣绳上");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or IOException or UnauthorizedAccessException)
        {
            if (!automatic) Error("读取剪贴板失败", ex);
        }
    }

    private void CopyImage(DeskCard card)
    {
        try
        {
            if (!File.Exists(card.ImagePath)) return;
            _skipClipboardUpdate = true;
            Clipboard.SetImage(LoadImage(card.ImagePath, 0));
            SetStatus("图片已复制 · Ctrl + V 可粘贴到其他应用");
        }
        catch (Exception ex) { _skipClipboardUpdate = false; Error("复制图片失败", ex); }
    }

    private void ClipboardToggle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _store.Settings.AutoCaptureClipboard = !_store.Settings.AutoCaptureClipboard;
            _store.SaveSettings(); UpdateChrome();
            SetStatus(_store.Settings.AutoCaptureClipboard
                ? "监听已开启：以后新复制的图片会自动保存到本机"
                : "剪贴板监听已关闭");
        }
        catch (Exception ex) { Error("保存设置失败", ex); }
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        { Description = "选择自动监听的截图目录（图片会复制到 DeskLine 本地库）", UseDescriptionForTitle = true };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _store.Settings.ExtraScreenshotFolder = dialog.SelectedPath;
        try
        {
            _store.SaveSettings(); StartWatchers();
            SetStatus("已监听：" + dialog.SelectedPath);
        }
        catch (Exception ex) { Error("设置监听目录失败", ex); }
    }

    private void StartWatchers()
    {
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            Path.Combine(pictures, "Screenshots"), Path.Combine(pictures, "屏幕截图"),
            Path.Combine(profile, "OneDrive", "Pictures", "Screenshots"),
            _store.Settings.ExtraScreenshotFolder
        };
        foreach (string path in candidates.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(path)) continue;
            try
            {
                var watcher = new FileSystemWatcher(path)
                {
                    Filter = "*.*", NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false
                };
                watcher.Created += Watcher_Created;
                watcher.Renamed += (_, e) => QueueScreenshot(e.FullPath);
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("监听文件夹失败：" + ex.Message); }
        }
    }

    private void Watcher_Created(object sender, FileSystemEventArgs args) => QueueScreenshot(args.FullPath);

    private void QueueScreenshot(string path)
    {
        if (!new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" }
            .Contains(Path.GetExtension(path).ToLowerInvariant())) return;
        // Windows can emit Created and Renamed for one screenshot. Queue only
        // once per path while it is still being written (thread-safe watcher callbacks).
        path = Path.GetFullPath(path);
        lock (_screenshotQueueLock)
        {
            if (!_queuedScreenshotPaths.Add(path)) return;
        }
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                await Task.Delay(550);
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    try
                    {
                        if (_store.AddImage(path))
                        {
                            _page = 0; RenderCards();
                            SetStatus("自动挂载新截图：" + Path.GetFileName(path));
                            SetExpanded(true);
                        }
                        return;
                    }
                    catch (UnauthorizedAccessException) { return; }
                    catch (Exception ex) when (ex is IOException or ArgumentException or
                        NotSupportedException or System.Runtime.InteropServices.COMException)
                    {
                        // The file can exist before its final PNG/JPEG bytes arrive.
                        await Task.Delay(400);
                    }
                }
                SetStatus("截图仍被占用，请稍后手动导入");
            }
            finally
            {
                lock (_screenshotQueueLock) _queuedScreenshotPaths.Remove(path);
            }
        }));
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e)
    {
        if (_page <= 0) return;
        if (_previewOpen) ClosePreview();
        _page--; RenderCards();
    }

    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (_page >= PageCount - 1) return;
        if (_previewOpen) ClosePreview();
        _page++; RenderCards();
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_previewOpen) ClosePreview();
        _pinnedOpen = !_pinnedOpen;
        if (_pinnedOpen) { _collapseTimer.Stop(); SetExpanded(true); }
        else if (!IsMouseOver) { _collapseTimer.Stop(); _collapseTimer.Start(); }
        UpdateChrome();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_store.RestoreLastDeleted()) { RenderCards(); SetStatus("已恢复最近删除的卡片"); }
        }
        catch (Exception ex) { Error("撤销删除失败", ex); }
    }

    private void CleanupDuplicateImages_Click(object sender, RoutedEventArgs e) => CleanupDuplicateImages();

    private void CleanupDuplicateImages()
    {
        try
        {
            int count = _store.ArchiveDuplicateImages();
            if (count > 0)
            {
                if (_previewOpen) ClosePreview();
                _page = 0;
                RenderCards();
                SetStatus($"已归档 {count} 张重复截图，可用「撤销」恢复");
            }
            else SetStatus("没有检测到重复截图");
        }
        catch (Exception ex) { Error("清理重复截图失败", ex); }
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
        => Process.Start(new ProcessStartInfo(_store.Root) { UseShellExecute = true });

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void SetStatus(string status)
    {
        _status = status; UpdateChrome();
    }

    private void UpdateChrome()
    {
        _palette?.UpdatePinState(_pinnedOpen);
        if (PageText is not null)
        {
            PageText.Text = $"{_page + 1} / {PageCount}";
            PrevButton.IsEnabled = _page > 0;
            NextButton.IsEnabled = _page < PageCount - 1;
        }
        // The status is available on the tray tooltip; no duplicate bottom bar.
        if (_trayIcon is not null)
        {
            string summary = "DeskLine · " + _status;
            _trayIcon.Text = summary.Length > 60 ? summary[..60] : summary;
        }
        if (_clipboardMenu is not null) _clipboardMenu.Checked = _store.Settings.AutoCaptureClipboard;
        if (_undoMenu is not null) _undoMenu.Enabled = _store.Deleted.Count > 0;
    }

    private void Error(string title, Exception ex)
    {
        SetStatus(title + "：" + ex.Message);
        MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
