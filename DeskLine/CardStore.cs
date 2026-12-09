using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace DeskLine;

public sealed class CardStore
{
    public string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskLine");
    public string Images => Path.Combine(Root, "Images");
    public string Trash => Path.Combine(Root, "Trash");
    private string Index => Path.Combine(Root, "cards.json");
    private string DeletedIndex => Path.Combine(Root, "deleted.json");
    private string SettingsIndex => Path.Combine(Root, "settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    public List<DeskCard> Cards { get; private set; } = new();
    public List<DeletedCard> Deleted { get; private set; } = new();
    public DeskSettings Settings { get; private set; } = new();

    public CardStore()
    {
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Trash);
        Cards = ReadJson(Index, new List<DeskCard>());
        Deleted = ReadJson(DeletedIndex, new List<DeletedCard>());
        Settings = ReadJson(SettingsIndex, new DeskSettings());
        // One-time migration from old hashes of PNG/JPEG file bytes to hashes
        // of decoded pixels. This prevents duplicates against existing cards.
        UpgradeImageFingerprints();
    }

    private T ReadJson<T>(string path, T fallback)
    {
        if (!File.Exists(path)) return fallback;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? fallback; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            try { File.Copy(path, Path.Combine(Trash, $"corrupt-{Path.GetFileNameWithoutExtension(path)}-{DateTime.Now:yyyyMMddHHmmss}.json"), true); }
            catch (IOException) { }
            return fallback;
        }
    }

    private static void WriteJson<T>(string path, T data)
    {
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(data, JsonOptions));
        File.Move(temporary, path, true);
    }

    // Persist the JSON source of truth, plus a human-readable read-only export.
    public void Save() { WriteJson(Index, Cards); ExportMarkdown(); }
    public void SaveSettings() => WriteJson(SettingsIndex, Settings);
    private void SaveDeleted() { WriteJson(DeletedIndex, Deleted); ExportMarkdown(); }

    private void ExportMarkdown()
    {
        string path = Path.Combine(Root, "DeskLine.md");
        var content = new System.Text.StringBuilder();
        content.AppendLine("# DeskLine · 本地卡片备份");
        content.AppendLine();
        content.AppendLine("> 此文件是只读备份导出，编辑后不会反向同步到应用。");
        content.AppendLine();
        content.AppendLine("## 正在晾衣绳上的卡片");
        foreach (var card in Cards)
        {
            content.AppendLine();
            content.AppendLine($"### {card.Kind} · {card.CreatedAt:yyyy-MM-dd HH:mm:ss}");
            if (card.Kind == "image") content.AppendLine($"图片文件：{card.ImagePath}");
            else content.AppendLine(card.Text);
            if (card.Kind == "todo") content.AppendLine(card.IsDone ? "状态：已完成" : "状态：未完成");
        }
        content.AppendLine();
        content.AppendLine("## 已归档的卡片");
        foreach (var deleted in Deleted)
        {
            content.AppendLine();
            content.AppendLine($"### {deleted.Card.Kind} · 归档于 {deleted.DeletedAt:yyyy-MM-dd HH:mm:ss}");
            content.AppendLine(deleted.Card.Kind == "image" ? deleted.Card.ImagePath : deleted.Card.Text);
        }
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content.ToString());
        File.Move(tmp, path, true);
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private bool HasContent(string fingerprint) => Cards.Any(c => c.Kind == "image" && c.Fingerprint == fingerprint);

    private static string FingerprintBytes(byte[] data, string extension)
    {
        try { return ImageFingerprint.FromEncodedBytes(data); }
        catch (Exception ex) when (extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) &&
            (ex is NotSupportedException or System.Runtime.InteropServices.COMException))
        {
            // WPF may lack a WebP decoder. Preserve the old import behaviour
            // only for this optional format; for PNG/JPEG, errors must propagate
            // so the screenshot watcher can retry an unfinished file.
            return "RAW-V1:" + Hash(data);
        }
    }

    private void UpgradeImageFingerprints()
    {
        bool changed = false;
        foreach (var card in Cards.Where(c => c.Kind == "image" &&
            !ImageFingerprint.IsPixelFingerprint(c.Fingerprint) &&
            !c.Fingerprint.StartsWith("RAW-V1:", StringComparison.Ordinal)))
        {
            if (!File.Exists(card.ImagePath)) continue;
            try
            {
                string fingerprint = FingerprintBytes(File.ReadAllBytes(card.ImagePath), Path.GetExtension(card.ImagePath));
                if (fingerprint == card.Fingerprint) continue;
                card.Fingerprint = fingerprint;
                changed = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException or OverflowException)
            {
                // A missing/broken older image must not block application startup.
            }
        }
        if (changed) WriteJson(Index, Cards);
    }

    /// <summary>
    /// User-triggered cleanup of pre-existing duplicates. Keep the newest card,
    /// archive the others in Trash so they remain recoverable through Undo.
    /// </summary>
    public int ArchiveDuplicateImages()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = Cards.Where(c => c.Kind == "image" &&
            !string.IsNullOrWhiteSpace(c.Fingerprint))
            .OrderByDescending(c => c.CreatedAt)
            .Where(c => !seen.Add(c.Fingerprint))
            .ToList();
        foreach (var duplicate in duplicates) Delete(duplicate);
        return duplicates.Count;
    }
    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public void AddText(string text, bool todo = false, string? colorHex = null, string? richRtf = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var progress = Checklist.Progress(text);
        Cards.Insert(0, new DeskCard { Kind = todo ? "todo" : "note", Text = text.Trim(),
            ColorHex = NoteColors.Normalize(colorHex),
            RichTextRtf = todo ? "" : richRtf ?? "",
            IsDone = todo && progress.Total > 0 && progress.Done == progress.Total });
        Save();
    }

    public void UpdateText(DeskCard card, string newText, string? colorHex = null, string? richRtf = null)
    {
        if (string.IsNullOrWhiteSpace(newText)) return;
        card.Text = newText.Trim();
        if (card.Kind == "note") card.RichTextRtf = richRtf ?? "";
        if (colorHex is not null) card.ColorHex = NoteColors.Normalize(colorHex);
        if (card.Kind == "todo")
        {
            var progress = Checklist.Progress(card.Text);
            if (progress.Total > 0) card.IsDone = progress.Done == progress.Total;
        }
        card.UpdatedAt = DateTime.Now; Save();
    }

    public void UpdateColor(DeskCard card, string colorHex)
    {
        if (card.Kind == "image") return;
        string next = NoteColors.Normalize(colorHex);
        if (NoteColors.Resolve(card) == next) return;
        card.ColorHex = next;
        card.UpdatedAt = DateTime.Now;
        Save();
    }

    public void ToggleDone(DeskCard card)
    {
        if (card.Kind != "todo") return;
        card.IsDone = !card.IsDone; card.UpdatedAt = DateTime.Now; Save();
    }

    public void ToggleChecklist(DeskCard card, int lineIndex)
    {
        string changed = Checklist.Toggle(card.Text, lineIndex);
        if (changed == card.Text) return;
        card.Text = changed;
        if (card.Kind == "todo")
        {
            var progress = Checklist.Progress(changed);
            card.IsDone = progress.Total > 0 && progress.Done == progress.Total;
        }
        card.UpdatedAt = DateTime.Now;
        Save();
    }

    public void TogglePinned(DeskCard card)
    {
        card.IsPinned = !card.IsPinned; card.UpdatedAt = DateTime.Now; Save();
    }

    public bool AddImage(string source)
    {
        if (!File.Exists(source) || !Extensions.Contains(Path.GetExtension(source).ToLowerInvariant())) return false;
        byte[] data = File.ReadAllBytes(source);
        string fingerprint = FingerprintBytes(data, Path.GetExtension(source));
        if (HasContent(fingerprint)) return false;
        string destination = Path.Combine(Images, Guid.NewGuid().ToString("N") + Path.GetExtension(source).ToLowerInvariant());
        File.WriteAllBytes(destination, data);
        Cards.Insert(0, new DeskCard { Kind = "image", ImagePath = destination, Fingerprint = fingerprint, Text = Path.GetFileName(source) });
        Save();
        return true;
    }

    public bool AddClipboardImage(BitmapSource bitmap)
    {
        // Identity must be computed from the same BGRA pixels as disk images,
        // before encoding clipboard data as PNG for storage.
        string fingerprint = ImageFingerprint.FromBitmap(bitmap);
        if (HasContent(fingerprint)) return false;
        byte[] data = EncodePng(bitmap);
        string destination = Path.Combine(Images, Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(destination, data);
        Cards.Insert(0, new DeskCard { Kind = "image", ImagePath = destination, Fingerprint = fingerprint, Text = "剪贴板截图" });
        Save();
        return true;
    }

    public void Delete(DeskCard card)
    {
        if (card.Kind == "image" && File.Exists(card.ImagePath))
        {
            string destination = Path.Combine(Trash, Path.GetFileName(card.ImagePath));
            File.Move(card.ImagePath, destination, true);
            card.ImagePath = destination;
        }
        Cards.Remove(card);
        Deleted.Insert(0, new DeletedCard { Card = card });
        Save(); SaveDeleted();
    }

    public bool RestoreLastDeleted()
    {
        if (Deleted.Count == 0) return false;
        var entry = Deleted[0];
        if (entry.Card.Kind == "image" && File.Exists(entry.Card.ImagePath))
        {
            string destination = Path.Combine(Images, Path.GetFileName(entry.Card.ImagePath));
            File.Move(entry.Card.ImagePath, destination, true);
            entry.Card.ImagePath = destination;
        }
        Cards.Insert(0, entry.Card);
        Deleted.RemoveAt(0);
        Save(); SaveDeleted();
        return true;
    }
}
