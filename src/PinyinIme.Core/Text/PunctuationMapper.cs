using System.Collections.Frozen;

namespace PinyinIme.Core.Text;

/// <summary>
/// Maps ASCII punctuation characters to full-width Chinese punctuation with alternating smart quotes,
/// composing-time apostrophe preservation, and numeric decimal/thousands separator handling.
/// </summary>
public sealed class PunctuationMapper
{
    private static readonly FrozenDictionary<char, string> StaticMappings = new Dictionary<char, string>
    {
        [','] = "，",
        ['.'] = "。",
        ['?'] = "？",
        ['!'] = "！",
        [':'] = "：",
        [';'] = "；",
        ['\\'] = "、",
        ['('] = "（",
        [')'] = "）",
        ['['] = "【",
        [']'] = "】",
        ['<'] = "《",
        ['>'] = "》",
        ['^'] = "……",
        ['_'] = "——"
    }.ToFrozenDictionary();

    private bool _doubleQuoteOpen;
    private bool _singleQuoteOpen;
    private bool _lastWasDigit;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="ch"/> should auto-commit the active
    /// Chinese composition and emit mapped Chinese punctuation (excludes <c>'</c>, <c>-</c>, <c>=</c>).
    /// </summary>
    public bool IsComposingAutoCommitPunctuation(char ch) =>
        ch == '"' || StaticMappings.ContainsKey(ch);

    /// <summary>
    /// Records a committed or passed-through ASCII character to maintain numeric separator context.
    /// </summary>
    public void NotifyDigitOrAsciiChar(char ch)
    {
        _lastWasDigit = ch is >= '0' and <= '9';
    }

    /// <summary>
    /// Updates numeric separator context based on whether <paramref name="text"/> ends with an ASCII digit.
    /// </summary>
    public void NotifyCommittedText(string? text)
    {
        _lastWasDigit = !string.IsNullOrEmpty(text) && text[^1] is >= '0' and <= '9';
    }

    /// <summary>
    /// Attempts to map <paramref name="inputChar"/> to Chinese punctuation (or an ASCII numeric separator
    /// for <c>.</c>/<c>,</c> immediately following a digit while not composing).
    /// Returns <see langword="null"/> when Chinese punctuation is disabled, when <c>'</c> is pressed while
    /// composing, or when <paramref name="inputChar"/> has no mapping.
    /// </summary>
    public string? TryMap(char inputChar, bool chinesePunctuationEnabled, bool isComposing)
    {
        if (!chinesePunctuationEnabled)
        {
            return null;
        }

        if (inputChar == '"')
        {
            _lastWasDigit = false;
            _doubleQuoteOpen = !_doubleQuoteOpen;
            return _doubleQuoteOpen ? "\u201C" : "\u201D";
        }

        if (inputChar == '\'')
        {
            if (isComposing)
            {
                return null;
            }

            _lastWasDigit = false;
            _singleQuoteOpen = !_singleQuoteOpen;
            return _singleQuoteOpen ? "\u2018" : "\u2019";
        }

        if (!isComposing && _lastWasDigit && (inputChar == '.' || inputChar == ','))
        {
            _lastWasDigit = false;
            return inputChar == '.' ? "." : ",";
        }

        if (StaticMappings.TryGetValue(inputChar, out var mapped))
        {
            _lastWasDigit = false;
            return mapped;
        }

        return null;
    }

    /// <summary>
    /// Resets quote alternation and numeric separator state (e.g., on focus change or mode reset).
    /// </summary>
    public void ResetState()
    {
        _doubleQuoteOpen = false;
        _singleQuoteOpen = false;
        _lastWasDigit = false;
    }
}
