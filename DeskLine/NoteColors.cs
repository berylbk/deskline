using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DeskLine;

/// <summary>
/// A small, stable palette shared by memo cards, checklist cards, and editing dialogs.
/// ColorHex lives in cards.json; empty values preserve older saved cards.
/// </summary>
public static class NoteColors
{
    public static readonly (string Name, string Hex)[] Palette =
    {
        ("奶油黄", "#FFF0AD"),
        ("薄荷绿", "#DDF1D6"),
        ("樱花粉", "#FBE0E6"),
        ("天空蓝", "#DDECFB"),
        ("薰衣草", "#E9DFFA"),
        ("米白色", "#FFF9EA")
    };

    public static string Resolve(DeskCard card)
    {
        if (IsSupported(card.ColorHex)) return card.ColorHex.ToUpperInvariant();
        // Legacy cards used their ID to choose one of the first four colors.
        int index = (int)((uint)card.Id.Aggregate(0, (h, ch) => unchecked(h * 31 + ch)) % 4);
        return Palette[index].Hex;
    }

    public static string Normalize(string? value)
        => IsSupported(value) ? value!.ToUpperInvariant() : Palette[0].Hex;

    public static bool IsSupported(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        Palette.Any(p => p.Hex.Equals(value, StringComparison.OrdinalIgnoreCase));

    public static SolidColorBrush Paint(string hex)
        => new((Color)ColorConverter.ConvertFromString(Normalize(hex)));

    public static StackPanel CreatePicker(string selected, Action<string> onChoose)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var buttons = new List<(string Hex, Border Ring)>();
        foreach (var (name, hex) in Palette)
        {
            var dot = new Ellipse { Width = 21, Height = 21, Fill = Paint(hex),
                Stroke = new SolidColorBrush(Color.FromRgb(171, 172, 164)), StrokeThickness = 0.7 };
            var ring = new Border { Width = 31, Height = 31, CornerRadius = new CornerRadius(16),
                Background = Brushes.Transparent, BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent, Child = dot, Padding = new Thickness(3) };
            var button = new Button { Width = 34, Height = 34, Content = ring, Padding = new Thickness(0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 0, 5, 0), Cursor = Cursors.Hand,
                ToolTip = "便签颜色：" + name, Focusable = false };
            string chosen = hex;
            button.Click += (_, _) =>
            {
                foreach (var entry in buttons) entry.Ring.BorderBrush =
                    entry.Hex == chosen ? new SolidColorBrush(Color.FromRgb(65, 93, 83)) : Brushes.Transparent;
                onChoose(chosen);
            };
            buttons.Add((hex, ring));
            row.Children.Add(button);
        }
        foreach (var entry in buttons)
            entry.Ring.BorderBrush = entry.Hex.Equals(selected, StringComparison.OrdinalIgnoreCase)
                ? new SolidColorBrush(Color.FromRgb(65, 93, 83)) : Brushes.Transparent;
        return row;
    }
}
