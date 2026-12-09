using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace DeskLine;

/// <summary>
/// A stand-alone, movable WPF palette. It does not move together with the rope.
/// Its position, folded state, and visibility are persisted by the MainWindow.
/// </summary>
public partial class ToolPaletteWindow : Window
{
    private const double ExpandedWidth = 435;
    private const double ExpandedHeight = 52;
    private const double CompactWidth = 106;
    private const double CompactHeight = 42;

    private readonly Action _newNote;
    private readonly Action _newTodo;
    private readonly Action _addImage;
    private readonly Action _paste;
    private readonly Action _togglePin;
    private readonly Action<double, double, bool, bool> _saveSettings;
    private readonly DispatcherTimer _foldTimer = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    private bool _collapsed;
    private bool _hidden;
    private bool _dragging;
    private bool _suppressHoverExpansion;

    public ToolPaletteWindow(
        Action newNote, Action newTodo, Action addImage, Action paste, Action togglePin,
        Action<double, double, bool, bool> saveSettings)
    {
        InitializeComponent();
        _newNote = newNote;
        _newTodo = newTodo;
        _addImage = addImage;
        _paste = paste;
        _togglePin = togglePin;
        _saveSettings = saveSettings;
        _foldTimer.Tick += (_, _) =>
        {
            _foldTimer.Stop();
            if (!_hidden && !_dragging && !IsMouseOver) SetCollapsed(true);
        };
        Loaded += (_, _) =>
        {
            // After an initial discoverable pause, shrink to the discreet grip.
            if (!_hidden && !_collapsed)
            {
                _foldTimer.Interval = TimeSpan.FromSeconds(5);
                _foldTimer.Start();
            }
        };
        LocationChanged += (_, _) =>
        {
            // DragMove fires this repeatedly; save once the drag completes.
            if (!_dragging && IsLoaded) SaveState();
        };
    }

    public void InitializePosition(double? x, double? y, bool collapsed, bool hidden)
    {
        _hidden = hidden;
        SetCollapsed(collapsed, persist: false);
        var bounds = SystemParameters.VirtualScreenWidth > 0
            ? new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight)
            : SystemParameters.WorkArea;
        double defaultX = SystemParameters.WorkArea.Right - ExpandedWidth - 24;
        double defaultY = SystemParameters.WorkArea.Top + 8;
        Left = ClampPosition(x ?? defaultX, bounds.Left, bounds.Right - Width);
        Top = ClampPosition(y ?? defaultY, bounds.Top, bounds.Bottom - Height);
    }

    private static double ClampPosition(double value, double low, double high)
        => Math.Max(low, Math.Min(Math.Max(low, high), value));

    private void SaveState() => _saveSettings(Left, Top, _collapsed, _hidden);

    private void SetCollapsed(bool collapsed, bool persist = true)
    {
        _foldTimer.Stop();
        _collapsed = collapsed;
        ExpandedHost.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CompactHost.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        Width = collapsed ? CompactWidth : ExpandedWidth;
        Height = collapsed ? CompactHeight : ExpandedHeight;
        // Keep the palette fully visible when expanding near a screen edge.
        var bounds = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Left = ClampPosition(Left, bounds.Left, bounds.Right - Width);
        Top = ClampPosition(Top, bounds.Top, bounds.Bottom - Height);
        if (persist) SaveState();
    }

    public void ShowPalette(bool expand = false)
    {
        _hidden = false;
        if (expand) SetCollapsed(false, persist: false);
        Show();
        if (expand)
        {
            _foldTimer.Interval = TimeSpan.FromSeconds(5);
            _foldTimer.Start();
        }
        SaveState();
    }

    public void HidePalette()
    {
        _foldTimer.Stop();
        _hidden = true;
        Hide();
        SaveState();
    }

    public void ToggleVisibility()
    {
        if (_hidden || !IsVisible) ShowPalette(expand: true);
        else HidePalette();
    }

    public bool IsPaletteHidden => _hidden;

    public void UpdatePinState(bool pinned)
        => PinButton.Content = pinned ? "◆ 已固定" : "◇ 固定";

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _foldTimer.Stop();
        _dragging = true;
        _suppressHoverExpansion = true;
        try { DragMove(); }
        catch (InvalidOperationException) { /* Mouse was released during drag start. */ }
        finally
        {
            _dragging = false;
            SaveState();
            e.Handled = true;
        }
    }

    private void Palette_MouseEnter(object sender, MouseEventArgs e)
    {
        _foldTimer.Stop();
        if (_collapsed && !_dragging && !_suppressHoverExpansion)
            SetCollapsed(false);
    }

    private void Palette_MouseLeave(object sender, MouseEventArgs e)
    {
        _suppressHoverExpansion = false;
        if (!_collapsed && !_hidden && !_dragging)
        {
            _foldTimer.Stop();
            _foldTimer.Interval = TimeSpan.FromMilliseconds(1100);
            _foldTimer.Start();
        }
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        _suppressHoverExpansion = true;
        SetCollapsed(true);
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        _suppressHoverExpansion = false;
        SetCollapsed(false);
    }

    private void Hide_Click(object sender, RoutedEventArgs e) => HidePalette();
    private void Note_Click(object sender, RoutedEventArgs e) => _newNote();
    private void Todo_Click(object sender, RoutedEventArgs e) => _newTodo();
    private void Image_Click(object sender, RoutedEventArgs e) => _addImage();
    private void Paste_Click(object sender, RoutedEventArgs e) => _paste();
    private void Pin_Click(object sender, RoutedEventArgs e) => _togglePin();

    private void Palette_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SetCollapsed(true); e.Handled = true; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _foldTimer.Stop();
        base.OnClosed(e);
    }
}
