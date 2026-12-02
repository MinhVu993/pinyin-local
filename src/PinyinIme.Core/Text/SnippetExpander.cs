using System.Globalization;
using System.Text;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Text;

/// <summary>
/// Result of expanding a snippet template, including the text to commit and how many
/// grapheme clusters (<c>Left</c> arrow steps) the caret should move back from the end.
/// </summary>
public readonly record struct ExpandedSnippet(string Text, int CursorLeftSteps);

/// <summary>
/// Single-pass template expander for reusable snippets supporting date/time tokens,
/// lazy clipboard injection, cursor positioning, and Simplified/Traditional conversion.
/// </summary>
public static class SnippetExpander
{
    public const int MaxClipboardLength = 2000;

    private const int MaxTokenNameLength = 9; // "clipboard".Length

    public static ExpandedSnippet Expand(
        string template,
        DateTimeOffset now,
        ChineseScriptMode scriptMode,
        IScriptConverter? scriptConverter = null,
        Func<string?>? clipboardProvider = null)
    {
        var (before, after, hasCursor) = ExpandParts(template, now, scriptMode, scriptConverter, clipboardProvider);
        var text = hasCursor ? string.Concat(before, after) : before;
        var cursorLeftSteps = hasCursor && after.Length > 0
            ? new StringInfo(after).LengthInTextElements
            : 0;

        return new ExpandedSnippet(text, cursorLeftSteps);
    }

    public static string FormatPreview(
        string template,
        DateTimeOffset now,
        ChineseScriptMode scriptMode,
        IScriptConverter? scriptConverter = null,
        Func<string?>? clipboardProvider = null,
        string cursorMarker = "│")
    {
        var (before, after, hasCursor) = ExpandParts(template, now, scriptMode, scriptConverter, clipboardProvider);
        if (!hasCursor)
        {
            return before;
        }

        return string.Concat(before, cursorMarker ?? string.Empty, after);
    }

    public static string BuildSingleLineSnippetPreview(string content, int maxChars = 44)
    {
        if (string.IsNullOrEmpty(content) || maxChars <= 0)
        {
            return string.Empty;
        }

        var withoutCursor = content.Replace("{cursor}", string.Empty, StringComparison.OrdinalIgnoreCase);
        var normalized = NormalizeLineEndings(withoutCursor);
        var singleLine = normalized.Replace("\n", " ↵ ", StringComparison.Ordinal).Trim();

        if (singleLine.Length <= maxChars)
        {
            return singleLine;
        }

        if (maxChars == 1)
        {
            return "…";
        }

        var cut = maxChars - 1;
        if (cut > 0 && char.IsHighSurrogate(singleLine[cut - 1]))
        {
            cut--;
        }

        var prefix = cut > 0 ? singleLine[..cut].TrimEnd() : string.Empty;
        return string.Concat(prefix, "…");
    }

    private static (string Before, string After, bool HasCursor) ExpandParts(
        string template,
        DateTimeOffset now,
        ChineseScriptMode scriptMode,
        IScriptConverter? scriptConverter,
        Func<string?>? clipboardProvider)
    {
        if (string.IsNullOrEmpty(template))
        {
            return (string.Empty, string.Empty, false);
        }

        var normalized = NormalizeLineEndings(template);
        var beforeBuilder = new StringBuilder(normalized.Length);
        StringBuilder? afterBuilder = null;
        var hasCursor = false;

        var clipboardLoaded = false;
        var clipboardValue = string.Empty;

        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (ch == '{' && TryMatchToken(normalized, i, out var tokenKind, out var closeIndex))
            {
                if (tokenKind == TokenKind.Cursor)
                {
                    if (!hasCursor)
                    {
                        hasCursor = true;
                        afterBuilder = new StringBuilder(Math.Max(0, normalized.Length - closeIndex - 1));
                    }
                }
                else
                {
                    var target = hasCursor ? afterBuilder! : beforeBuilder;
                    switch (tokenKind)
                    {
                        case TokenKind.Date:
                            target.Append(now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                            break;
                        case TokenKind.DateVn:
                            target.Append(now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
                            break;
                        case TokenKind.DateCn:
                            target.Append(now.ToString("yyyy年M月d日", CultureInfo.InvariantCulture));
                            break;
                        case TokenKind.Time:
                            target.Append(now.ToString("HH:mm", CultureInfo.InvariantCulture));
                            break;
                        case TokenKind.Clipboard:
                            if (!clipboardLoaded)
                            {
                                clipboardLoaded = true;
                                clipboardValue = ReadClipboardSafely(clipboardProvider);
                            }

                            target.Append(clipboardValue);
                            break;
                    }
                }

                i = closeIndex;
                continue;
            }

            (hasCursor ? afterBuilder! : beforeBuilder).Append(ch);
        }

        var rawBefore = beforeBuilder.ToString();
        var rawAfter = hasCursor ? afterBuilder!.ToString() : string.Empty;

        var convertedBefore = ConvertScript(rawBefore, scriptMode, scriptConverter);
        var convertedAfter = hasCursor ? ConvertScript(rawAfter, scriptMode, scriptConverter) : string.Empty;

        return (convertedBefore, convertedAfter, hasCursor);
    }

    private static bool TryMatchToken(string text, int openIndex, out TokenKind kind, out int closeIndex)
    {
        kind = TokenKind.None;
        closeIndex = -1;

        var maxClose = Math.Min(text.Length - 1, openIndex + MaxTokenNameLength + 1);
        for (var j = openIndex + 1; j <= maxClose; j++)
        {
            var c = text[j];
            if (c == '{')
            {
                return false;
            }

            if (c != '}')
            {
                continue;
            }

            var name = text.AsSpan(openIndex + 1, j - openIndex - 1);
            if (name.Equals("date", StringComparison.OrdinalIgnoreCase))
            {
                kind = TokenKind.Date;
                closeIndex = j;
                return true;
            }

            if (name.Equals("date_vn", StringComparison.OrdinalIgnoreCase))
            {
                kind = TokenKind.DateVn;
                closeIndex = j;
                return true;
            }

            if (name.Equals("date_cn", StringComparison.OrdinalIgnoreCase))
            {
                kind = TokenKind.DateCn;
                closeIndex = j;
                return true;
            }

            if (name.Equals("time", StringComparison.OrdinalIgnoreCase))
            {
                kind = TokenKind.Time;
                closeIndex = j;
                return true;
            }

            if (name.Equals("clipboard", StringComparison.OrdinalIgnoreCase))
            {
                kind = TokenKind.Clipboard;
                closeIndex = j;
                return true;
            }

            if (name.Equals("cursor", StringComparison.OrdinalIgnoreCase))
            {
                kind = TokenKind.Cursor;
                closeIndex = j;
                return true;
            }

            return false;
        }

        return false;
    }

    private static string ReadClipboardSafely(Func<string?>? clipboardProvider)
    {
        if (clipboardProvider is null)
        {
            return string.Empty;
        }

        string? raw;
        try
        {
            raw = clipboardProvider();
        }
        catch
        {
            return string.Empty;
        }

        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var capacity = Math.Min(raw.Length, MaxClipboardLength);
        var sb = new StringBuilder(capacity);
        var i = 0;

        for (; i < raw.Length && sb.Length < MaxClipboardLength; i++)
        {
            var ch = raw[i];
            if (ch == '\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '\n')
                {
                    i++;
                }

                sb.Append('\n');
            }
            else
            {
                sb.Append(ch);
            }
        }

        if (i < raw.Length && sb.Length == MaxClipboardLength && char.IsHighSurrogate(sb[^1]))
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    private static string ConvertScript(string part, ChineseScriptMode scriptMode, IScriptConverter? scriptConverter)
    {
        if (part.Length == 0 || scriptConverter is null)
        {
            return part;
        }

        return scriptConverter.Convert(part, scriptMode) ?? string.Empty;
    }

    private static string NormalizeLineEndings(string value)
        => value.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n');

    private enum TokenKind
    {
        None,
        Date,
        DateVn,
        DateCn,
        Time,
        Clipboard,
        Cursor
    }
}

