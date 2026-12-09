using System;
using System.Collections.Generic;

namespace DeskLine;

public sealed class DeskCard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    // image | note | todo; v0.1 files are accepted unchanged.
    public string Kind { get; set; } = "note";
    public string Text { get; set; } = "";
    // Rich note formatting (Base64 RTF). Text remains the readable plain-text backup.
    public string RichTextRtf { get; set; } = "";
    // Empty means a legacy card: keep its former deterministic paper color.
    public string ColorHex { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public bool IsDone { get; set; }
    public bool IsPinned { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public sealed class DeletedCard
{
    public DeskCard Card { get; set; } = new();
    public DateTime DeletedAt { get; set; } = DateTime.Now;
}

public sealed class DeskSettings
{
    // Explicit opt-in: clipboard images may contain personal information.
    public bool AutoCaptureClipboard { get; set; } = false;
    public string ExtraScreenshotFolder { get; set; } = "";
    // Floating toolbar preferences (null means first-launch default position).
    public double? PaletteLeft { get; set; }
    public double? PaletteTop { get; set; }
    public bool PaletteCollapsed { get; set; } = false;
    public bool PaletteHidden { get; set; } = false;
}
