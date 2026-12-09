using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DeskLine;

/// <summary>
/// Rich formatting for memo cards. cards.json retains Text for backwards compatibility,
/// while RichTextRtf contains Base64-encoded RTF for per-range font size/weight/color.
/// No external dependency, and legacy plain-text notes still load normally.
/// </summary>
public static class RichNoteCodec
{
    public static string PlainText(FlowDocument document)
        => new TextRange(document.ContentStart, document.ContentEnd).Text.TrimEnd('\r', '\n').Trim();

    public static string SaveRtf(FlowDocument document)
    {
        using var stream = new MemoryStream();
        new TextRange(document.ContentStart, document.ContentEnd).Save(stream, DataFormats.Rtf);
        return Convert.ToBase64String(stream.ToArray());
    }

    /// <summary>Load a note's saved RTF. Damaged or older documents fall back to plain text.</summary>
    public static FlowDocument Load(string plainText, string? base64Rtf)
    {
        var doc = NewDocument();
        if (!string.IsNullOrWhiteSpace(base64Rtf))
        {
            try
            {
                byte[] payload = Convert.FromBase64String(base64Rtf);
                if (payload.Length > 4 * 1024 * 1024) throw new InvalidDataException("RTF size limit exceeded");
                using var stream = new MemoryStream(payload);
                new TextRange(doc.ContentStart, doc.ContentEnd).Load(stream, DataFormats.Rtf);
                return doc;
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or NotSupportedException)
            {
                // Keep the readable plain-text copy if formatting is damaged.
            }
        }
        doc.Blocks.Clear();
        doc.Blocks.Add(new Paragraph(new Run(plainText ?? "")) { Margin = new Thickness(0) });
        return doc;
    }

    private static FlowDocument NewDocument() => new()
    {
        FontFamily = new FontFamily("Microsoft YaHei UI"),
        FontSize = 15,
        Foreground = new SolidColorBrush(Color.FromRgb(58, 62, 54)),
        PagePadding = new Thickness(0),
        LineHeight = double.NaN
    };

    /// <summary>
    /// Render formatted memo text in ordinary WPF TextBlock inlines, so the small hanging
    /// cards remain clickable and scrollable without embedding an interactive editor.
    /// </summary>
    public static TextBlock CreatePreview(string plainText, string? base64Rtf, bool large)
    {
        var preview = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            Width = large ? 400 : 174,
            Foreground = new SolidColorBrush(Color.FromRgb(65, 72, 62)),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = large ? 15 : 12.3
        };
        if (string.IsNullOrWhiteSpace(base64Rtf))
        {
            preview.Text = plainText;
            return preview;
        }
        var doc = Load(plainText, base64Rtf);
        bool firstParagraph = true;
        foreach (Block block in doc.Blocks)
        {
            if (block is not Paragraph paragraph) continue;
            if (!firstParagraph) preview.Inlines.Add(new LineBreak());
            firstParagraph = false;
            foreach (Inline inline in paragraph.Inlines)
                CopyInline(inline, preview.Inlines, large);
        }
        if (firstParagraph) preview.Text = plainText;
        return preview;
    }

    private static void CopyInline(Inline source, InlineCollection destination, bool large)
    {
        if (source is LineBreak)
        {
            destination.Add(new LineBreak());
            return;
        }
        if (source is Run sourceRun)
        {
            double scale = large ? 1 : 0.82;
            double size = sourceRun.FontSize;
            if (double.IsNaN(size) || size <= 0) size = 15;
            var copy = new Run(sourceRun.Text)
            {
                FontFamily = sourceRun.FontFamily,
                FontSize = Math.Clamp(size * scale, large ? 9 : 8, large ? 42 : 32),
                FontWeight = sourceRun.FontWeight,
                FontStyle = sourceRun.FontStyle,
                Foreground = sourceRun.Foreground,
                TextDecorations = sourceRun.TextDecorations
            };
            destination.Add(copy);
            return;
        }
        if (source is Span span)
        {
            foreach (Inline child in span.Inlines)
                CopyInline(child, destination, large);
        }
    }
}
