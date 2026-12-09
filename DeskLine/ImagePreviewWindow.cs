using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DeskLine;

public sealed class ImagePreviewWindow : Window
{
    private readonly string _path;

    public ImagePreviewWindow(string path)
    {
        _path = path;
        Title = "DeskLine · 图片预览";
        Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/DeskLine.ico"));
        Width = 870; Height = 625;
        MinWidth = 490; MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(23, 31, 46));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var grid = new Grid { Margin = new Thickness(18) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var copy = new Button { Content = "复制图片", MinWidth = 92, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 5, 12, 5) };
        copy.Click += (_, _) =>
        {
            var image = LoadFull();
            Clipboard.SetImage(image);
        };
        var save = new Button { Content = "另存为", MinWidth = 83, Padding = new Thickness(12, 5, 12, 5) };
        save.Click += (_, _) =>
        {
            var dialog = new SaveFileDialog { FileName = Path.GetFileName(_path), Filter = "图片文件|*" + Path.GetExtension(_path) };
            if (dialog.ShowDialog() == true) File.Copy(_path, dialog.FileName, true);
        };
        buttons.Children.Add(copy); buttons.Children.Add(save);
        DockPanel.SetDock(buttons, Dock.Right); header.Children.Add(buttons);
        header.Children.Add(new TextBlock { Text = "图片预览 · Esc 关闭", FontSize = 15,
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        grid.Children.Add(header);
        var imageView = new Image { Source = LoadFull(), Stretch = Stretch.Uniform, Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetRow(imageView, 1); grid.Children.Add(imageView);
        Content = grid;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private BitmapSource LoadFull()
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.UriSource = new Uri(_path); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit(); bitmap.Freeze();
        return bitmap;
    }
}
