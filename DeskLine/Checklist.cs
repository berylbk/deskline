using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DeskLine;

public readonly record struct ChecklistLine(int Index, string Text, bool Done);

public static class Checklist
{
    private static readonly Regex Pattern = new(@"^(\s*[-*]\s*\[)([ xX])(\]\s*)(.*)$", RegexOptions.Compiled);

    public static IReadOnlyList<ChecklistLine> Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var result = new List<ChecklistLine>();
        for (int i = 0; i < lines.Length; i++)
        {
            var match = Pattern.Match(lines[i]);
            if (match.Success)
                result.Add(new ChecklistLine(i, match.Groups[4].Value,
                    match.Groups[2].Value.Equals("x", StringComparison.OrdinalIgnoreCase)));
        }
        return result;
    }

    public static string Toggle(string text, int lineIndex)
    {
        string newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lineIndex < 0 || lineIndex >= lines.Length) return text;
        var match = Pattern.Match(lines[lineIndex]);
        if (!match.Success) return text;
        bool done = match.Groups[2].Value.Equals("x", StringComparison.OrdinalIgnoreCase);
        lines[lineIndex] = match.Groups[1].Value + (done ? " " : "x") +
                           match.Groups[3].Value + match.Groups[4].Value;
        return string.Join(newLine, lines);
    }

    public static (int Done, int Total) Progress(string text)
    {
        var items = Parse(text);
        return (items.Count(x => x.Done), items.Count);
    }
}
