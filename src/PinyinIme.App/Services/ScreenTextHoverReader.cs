using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using PinyinIme.Core.Storage;

namespace PinyinIme.App.Services;

/// <summary>
/// Reads Hanzi text under a screen coordinate using Windows UI Automation (TextPattern, ValuePattern, Name).
/// All UIA calls are guarded so inaccessible, elevated, or unresponsive windows never throw.
/// </summary>
public sealed class ScreenTextHoverReader
{
    private const int MaxTextChars = 400;
    private const int SentenceSplitThreshold = 80;

    private static readonly HashSet<string> IgnoredElementNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Chrome Legacy Window",
        "Intermediate D3D Window",
        "Desktop",
        "Program Manager",
        "Taskbar"
    };

    public (string Text, int AnchorIndex, bool IsSelection)? TryReadTextAtScreenPoint(int screenX, int screenY, IntPtr excludeHwnd)
    {
        try
        {
            var point = new System.Windows.Point(screenX, screenY);
            var element = AutomationElement.FromPoint(point);
            if (element is null)
            {
                return null;
            }

            if (excludeHwnd != IntPtr.Zero && element.Current.NativeWindowHandle == excludeHwnd.ToInt32())
            {
                return null;
            }

            // 1. Prefer TextPattern (browsers, editors, Office, modern apps, WPF/WinUI text).
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern textPattern)
            {
                var textResult = TryReadFromTextPattern(textPattern, point);
                if (textResult.HasValue)
                {
                    return textResult;
                }
            }

            // 1b. Check FocusedElement for an active text selection (helps when cursor is over a wrapper/Chromium host).
            var focusedSelection = TryReadFocusedSelection(excludeHwnd);
            if (focusedSelection.HasValue)
            {
                return focusedSelection;
            }

            // 2. Fallback: ValuePattern (text boxes, address bars, legacy inputs).
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern valuePattern)
            {
                var value = Truncate(valuePattern.Current.Value, MaxTextChars);
                if (HasTranslatableText(value))
                {
                    return (value, 0, false);
                }
            }

            // 3. Fallback: Element Name (labels, buttons, menu items, web links, list items).
            var name = Truncate(element.Current.Name, MaxTextChars);
            if (!IgnoredElementNames.Contains(name) && HasTranslatableText(name))
            {
                return (name, 0, false);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static (string Text, int AnchorIndex, bool IsSelection)? TryReadFocusedSelection(IntPtr excludeHwnd)
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                return null;
            }

            if (excludeHwnd != IntPtr.Zero && focused.Current.NativeWindowHandle == excludeHwnd.ToInt32())
            {
                return null;
            }

            if (focused.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern textPattern)
            {
                var selections = textPattern.GetSelection();
                if (selections is not null && selections.Length > 0)
                {
                    var selected = Truncate(selections[0]?.GetText(MaxTextChars), MaxTextChars);
                    if (HasTranslatableText(selected))
                    {
                        return (selected, 0, true);
                    }
                }
            }
        }
        catch
        {
            // Ignore inaccessible focused elements.
        }

        return null;
    }

    private static (string Text, int AnchorIndex, bool IsSelection)? TryReadFromTextPattern(TextPattern textPattern, System.Windows.Point point)
    {
        try
        {
            // 1. Prioritize highlighted/selected text if it contains translatable text (Hanzi or Vietnamese/Latin).
            try
            {
                var selections = textPattern.GetSelection();
                if (selections is not null && selections.Length > 0)
                {
                    var selectedRaw = selections[0]?.GetText(MaxTextChars);
                    var selected = Truncate(selectedRaw, MaxTextChars);
                    if (HasTranslatableText(selected))
                    {
                        return (selected, 0, true);
                    }
                }
            }
            catch
            {
                // Some providers throw on GetSelection(); fall through to RangeFromPoint.
            }

            var range = textPattern.RangeFromPoint(point);
            if (range is null)
            {
                return null;
            }

            // 2. Try expanding to enclosing line for full-sentence context.
            try
            {
                var lineRange = range.Clone();
                lineRange.ExpandToEnclosingUnit(TextUnit.Line);
                var lineRaw = lineRange.GetText(MaxTextChars);
                if (HasTranslatableText(lineRaw))
                {
                    var cursorOffset = 0;
                    try
                    {
                        var prefixRange = lineRange.Clone();
                        prefixRange.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
                        cursorOffset = prefixRange.GetText(MaxTextChars)?.Length ?? 0;
                    }
                    catch
                    {
                        cursorOffset = 0;
                    }

                    var sentence = ExtractSentenceAroundCursor(lineRaw, cursorOffset);
                    var trimmed = Truncate(sentence, MaxTextChars);
                    if (HasTranslatableText(trimmed))
                    {
                        return (trimmed, 0, false);
                    }
                }
            }
            catch
            {
                // Fall through to character window / word unit.
            }

            // 3. Fallback: small character window around cursor.
            var expanded = range.Clone();
            var movedBack = expanded.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -2);
            expanded.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 8);

            var text = expanded.GetText(16);
            if (HasTranslatableText(text))
            {
                return (text, Math.Abs(movedBack), false);
            }

            // 4. Fallback to enclosing word unit.
            var wordRange = range.Clone();
            wordRange.ExpandToEnclosingUnit(TextUnit.Word);
            var wordText = wordRange.GetText(16);
            if (HasTranslatableText(wordText))
            {
                return (wordText, 0, false);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string ExtractSentenceAroundCursor(string lineText, int cursorOffset)
    {
        var trimmed = lineText.Trim();
        if (trimmed.Length <= SentenceSplitThreshold)
        {
            return trimmed;
        }

        var clamped = Math.Clamp(cursorOffset, 0, Math.Max(0, lineText.Length - 1));
        var start = 0;
        for (var i = clamped - 1; i >= 0; i--)
        {
            if (IsSentenceBoundary(lineText[i]))
            {
                start = i + 1;
                break;
            }
        }

        var end = lineText.Length;
        for (var i = clamped; i < lineText.Length; i++)
        {
            if (IsSentenceBoundary(lineText[i]))
            {
                end = lineText[i] is '\r' or '\n' ? i : i + 1;
                break;
            }
        }

        if (end <= start)
        {
            return trimmed;
        }

        var slice = lineText[start..end].Trim();
        return string.IsNullOrWhiteSpace(slice) ? trimmed : slice;
    }

    private static bool IsSentenceBoundary(char ch)
        => ch is '。' or '！' or '？' or '.' or '!' or '?' or '\r' or '\n';

    private static bool HasTranslatableText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (JsonTypingStatsStore.CountHanziChars(value) > 0)
        {
            return true;
        }

        var letterCount = 0;
        foreach (var ch in value)
        {
            if (char.IsLetter(ch))
            {
                letterCount++;
                if (letterCount >= 2)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen];
    }
}
