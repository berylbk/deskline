using System;

namespace DeskLine;

/// <summary>
/// Windows adaptation of the high-level layout concepts used by SunMemo LineView.swift.
/// Mathematical layout only: no Swift code, no dependency on WPF.
/// </summary>
public static class ClotheslineLayout
{
    public const double RopeTop = 31;
    public const double EdgeInset = 22;
    public const double NaturalSpacing = 205;
    public const double MinimumSpacing = 45;
    public const double MaximumSag = 32;
    public const int CardsPerPage = 12;

    public static double Sag(double width) => Math.Min(MaximumSag, Math.Max(0, width) * 0.018);

    public static double RopeY(double x, double width)
    {
        if (width <= 0) return RopeTop;
        double t = Math.Clamp(x / width, 0, 1);
        return RopeTop + 4 * Sag(width) * t * (1 - t);
    }

    public static double Spacing(int count, double width)
    {
        if (count <= 1) return NaturalSpacing;
        double available = Math.Max(240, width - 270);
        return Math.Min(NaturalSpacing, Math.Max(MinimumSpacing, available / (count - 1)));
    }

    public static double AnchorX(int index, int count, double width)
    {
        double step = Spacing(count, width);
        double span = Math.Max(0, count - 1) * step;
        return width / 2 - span / 2 + index * step;
    }

    public static double FanOffset(int index, int hoverIndex)
    {
        if (hoverIndex < 0 || index == hoverIndex) return 0;
        int distance = Math.Abs(index - hoverIndex);
        double direction = index < hoverIndex ? -1 : 1;
        return direction * 28 * Math.Exp(-0.68 * (distance - 1));
    }

    public static double FanRotation(int index, int hoverIndex)
    {
        if (hoverIndex < 0 || index == hoverIndex) return 0;
        int distance = Math.Abs(index - hoverIndex);
        double direction = index < hoverIndex ? -1 : 1;
        return direction * 2.2 * Math.Exp(-0.68 * (distance - 1));
    }
}
