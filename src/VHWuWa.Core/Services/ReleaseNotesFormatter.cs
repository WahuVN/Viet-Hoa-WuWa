using System.Text.RegularExpressions;

namespace VHWuWa.Core.Services;

/// <summary>Render ordinary GitHub release Markdown as readable, non-interactive text.</summary>
public static class ReleaseNotesFormatter
{
    public static string PlainText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var text = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @"(?m)^[ \t]{0,3}#{1,6}[ \t]+", "");
        text = Regex.Replace(text, @"(?m)^[ \t]*(?:-{3,}|\*{3,}|_{3,})[ \t]*$", "");
        text = Regex.Replace(text, @"(?m)^[ \t]*[-+*][ \t]+", "• ");
        text = Regex.Replace(text, @"\[([^\]\r\n]+)\]\((https?://[^)\r\n]+)\)", "$1 ($2)");
        text = Regex.Replace(text, @"\*\*([^*\r\n]+)\*\*|__([^_\r\n]+)__", m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        text = Regex.Replace(text, @"(?<!\*)\*([^*\r\n]+)\*(?!\*)", "$1");
        text = Regex.Replace(text, @"(?m)^[ \t]*"+new string((char)96,3)+@"[^\r\n]*$", "");
        text = Regex.Replace(text, @"(?<!\\)"+ (char)96 + @"([^"+ (char)96 + @"\r\n]+)"+ (char)96, "$1");
        return Regex.Replace(text, @"\n[ \t]*\n(?:[ \t]*\n)+", "\n\n").Trim();
    }

    public static string Summary(string? plainText, int maxLength = 150)
    {
        if (string.IsNullOrWhiteSpace(plainText)) return "";
        if (maxLength < 8) throw new ArgumentOutOfRangeException(nameof(maxLength));
        var text = Regex.Replace(plainText.Trim(), @"\s+", " ");
        if (text.Length <= maxLength) return text;
        var end = text.LastIndexOf(' ', maxLength - 1);
        if (end < maxLength / 2) end = maxLength - 1;
        return text[..end].TrimEnd() + "…";
    }
}
