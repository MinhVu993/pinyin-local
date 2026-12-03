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
    private const int MaxFallbackChars = 64;

    public (string Text, int AnchorIndex)? TryReadTextAtScreenPoint(int screenX, int screenY, IntPtr excludeHwnd)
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

            // 2. Fallback: ValuePattern (text boxes, address bars, legacy inputs).
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern valuePattern)
            {
                var value = Truncate(valuePattern.Current.Value, MaxFallbackChars);
                if (JsonTypingStatsStore.CountHanziChars(value) > 0)
                {
                    return (value, 0);
                }
            }

            // 3. Fallback: Element Name (labels, buttons, menu items, web links, list items).
            var name = Truncate(element.Current.Name, MaxFallbackChars);
            if (JsonTypingStatsStore.CountHanziChars(name) > 0)
            {
                return (name, 0);
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static (string Text, int AnchorIndex)? TryReadFromTextPattern(TextPattern textPattern, System.Windows.Point point)
    {
        try
        {
            var range = textPattern.RangeFromPoint(point);
            if (range is null)
            {
                return null;
            }

            var expanded = range.Clone();
            var movedBack = expanded.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -2);
            expanded.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 8);

            var text = expanded.GetText(16);
            if (!string.IsNullOrWhiteSpace(text) && JsonTypingStatsStore.CountHanziChars(text) > 0)
            {
                return (text, Math.Abs(movedBack));
            }

            // Fallback to enclosing word unit
            var wordRange = range.Clone();
            wordRange.ExpandToEnclosingUnit(TextUnit.Word);
            var wordText = wordRange.GetText(16);
            if (!string.IsNullOrWhiteSpace(wordText) && JsonTypingStatsStore.CountHanziChars(wordText) > 0)
            {
                return (wordText, 0);
            }

            return null;
        }
        catch
        {
            return null;
        }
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
