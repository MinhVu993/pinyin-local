using System.Collections.Frozen;
using System.Text;

namespace PinyinIme.Core.Text;

public readonly record struct PunctuationOutput(string Text, int CursorLeftSteps = 0);

/// <summary>
/// Maps ASCII punctuation characters to full-width Chinese punctuation with alternating smart quotes,
/// optional bracket/quote auto-pairing, composing-time apostrophe preservation, and smart ASCII context
/// handling for numbers, times, URLs, emails, and Windows file paths.
/// </summary>
public sealed class PunctuationMapper
{
    private const int MaxAsciiTokenLength = 32;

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

    private readonly StringBuilder _asciiToken = new(MaxAsciiTokenLength);
    private bool _asciiTokenTruncated;
    private bool _asciiContextLatched;
    private bool _doubleQuoteOpen;
    private bool _singleQuoteOpen;
    private bool _lastWasDigit;

    /// <summary>
    /// Returns <see langword="true"/> when the active rolling ASCII token indicates a URL/URI,
    /// Windows drive path, or email address.
    /// </summary>
    public bool IsAsciiContextActive => _asciiContextLatched;

    /// <summary>
    /// Returns <see langword="true"/> when a <c>'/'</c> keystroke should be treated as part of an ASCII
    /// URL/path token (e.g. after <c>https:</c> or <c>D:</c>) rather than triggering a slash utility command.
    /// </summary>
    public bool IsSlashAsciiContext => _asciiContextLatched || IsWindowsDriveColonCurrentToken();

    /// <summary>
    /// Returns <see langword="true"/> when the most recent tracked ASCII character was a digit (<c>'0'..'9'</c>).
    /// </summary>
    public bool LastWasDigit => _lastWasDigit;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="ch"/> should auto-commit the active
    /// Chinese composition and emit mapped Chinese punctuation (excludes <c>'</c>, <c>-</c>, <c>=</c>).
    /// </summary>
    public bool IsComposingAutoCommitPunctuation(char ch) =>
        ch == '"' || StaticMappings.ContainsKey(ch);

    /// <summary>
    /// Records a committed or passed-through ASCII character to maintain numeric separator and
    /// URL/path/email token context.
    /// </summary>
    public void NotifyDigitOrAsciiChar(char ch)
    {
        if (ch is < '!' or > '~')
        {
            ClearAsciiContext();
            return;
        }

        AppendAsciiTokenChar(ch);
        _lastWasDigit = ch is >= '0' and <= '9';
    }

    /// <summary>
    /// Updates numeric separator and rolling ASCII token context from committed text.
    /// </summary>
    public void NotifyCommittedText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            ClearAsciiContext();
            return;
        }

        foreach (var ch in text)
        {
            NotifyDigitOrAsciiChar(ch);
        }
    }

    /// <summary>
    /// Attempts to map <paramref name="inputChar"/> to Chinese punctuation (or an ASCII punctuation character
    /// in numeric/time/URL/email/path context while not composing).
    /// Returns <see langword="null"/> when Chinese punctuation is disabled, when <c>'</c> is pressed while
    /// composing, or when <paramref name="inputChar"/> has no mapping.
    /// </summary>
    public string? TryMap(char inputChar, bool chinesePunctuationEnabled, bool isComposing) =>
        TryMapWithCursor(inputChar, chinesePunctuationEnabled, autoPairEnabled: false, isComposing)?.Text;

    /// <summary>
    /// Attempts to map <paramref name="inputChar"/> to punctuation with optional cursor-left steps
    /// for auto-paired brackets and quotes.
    /// </summary>
    public PunctuationOutput? TryMapWithCursor(
        char inputChar,
        bool chinesePunctuationEnabled,
        bool autoPairEnabled,
        bool isComposing)
    {
        if (!chinesePunctuationEnabled)
        {
            return null;
        }

        if (inputChar == '\'' && isComposing)
        {
            return null;
        }

        if (!isComposing && TryMapAsciiContext(inputChar, out var asciiOutput))
        {
            return asciiOutput;
        }

        if (autoPairEnabled && TryMapAutoPair(inputChar, out var pairedOutput))
        {
            ClearAsciiContext();
            return pairedOutput;
        }

        if (inputChar == '"')
        {
            ClearAsciiContext();
            _doubleQuoteOpen = !_doubleQuoteOpen;
            return new PunctuationOutput(_doubleQuoteOpen ? "\u201C" : "\u201D", 0);
        }

        if (inputChar == '\'')
        {
            ClearAsciiContext();
            _singleQuoteOpen = !_singleQuoteOpen;
            return new PunctuationOutput(_singleQuoteOpen ? "\u2018" : "\u2019", 0);
        }

        if (StaticMappings.TryGetValue(inputChar, out var mapped))
        {
            ClearAsciiContext();
            return new PunctuationOutput(mapped, 0);
        }

        return null;
    }

    /// <summary>
    /// Resets quote alternation, numeric separator, and rolling ASCII token state.
    /// </summary>
    public void ResetState()
    {
        _doubleQuoteOpen = false;
        _singleQuoteOpen = false;
        ClearAsciiContext();
    }

    private bool TryMapAsciiContext(char inputChar, out PunctuationOutput output)
    {
        Span<char> buffer = stackalloc char[MaxAsciiTokenLength];
        var len = _asciiToken.Length;
        if (len > 0)
        {
            _asciiToken.CopyTo(0, buffer, len);
        }

        ReadOnlySpan<char> token = buffer[..len];

        var preserveAscii =
            (inputChar == ':' && (_lastWasDigit || (!_asciiTokenTruncated && (IsUriSchemeToken(token) || IsSingleAsciiLetter(token)))))
            || (inputChar is '\\' or '/' && !_asciiTokenTruncated && IsWindowsDriveColon(token))
            || (inputChar == '.' && !_asciiTokenTruncated && IsWwwPrefix(token))
            || (_lastWasDigit && (inputChar == '.' || inputChar == ','))
            || (IsAsciiContextActive && IsAsciiContextPunctuation(inputChar));

        if (!preserveAscii)
        {
            output = default;
            return false;
        }

        AppendAsciiTokenChar(inputChar);
        _lastWasDigit = false;
        output = new PunctuationOutput(inputChar.ToString(), 0);
        return true;
    }

    private static bool TryMapAutoPair(char inputChar, out PunctuationOutput output)
    {
        switch (inputChar)
        {
            case '(':
                output = new PunctuationOutput("（）", 1);
                return true;
            case '[':
                output = new PunctuationOutput("【】", 1);
                return true;
            case '<':
                output = new PunctuationOutput("《》", 1);
                return true;
            case '"':
                output = new PunctuationOutput("\u201C\u201D", 1);
                return true;
            case '\'':
                output = new PunctuationOutput("\u2018\u2019", 1);
                return true;
            default:
                output = default;
                return false;
        }
    }

    private void AppendAsciiTokenChar(char ch)
    {
        if (_asciiToken.Length >= MaxAsciiTokenLength)
        {
            _asciiToken.Remove(0, _asciiToken.Length - MaxAsciiTokenLength + 1);
            _asciiTokenTruncated = true;
        }

        _asciiToken.Append(ch);
        if (!_asciiContextLatched && MatchesAsciiContext())
        {
            _asciiContextLatched = true;
        }
    }

    private void ClearAsciiContext()
    {
        _asciiToken.Clear();
        _asciiTokenTruncated = false;
        _asciiContextLatched = false;
        _lastWasDigit = false;
    }

    private bool MatchesAsciiContext()
    {
        var len = _asciiToken.Length;
        if (len < 2)
        {
            return false;
        }

        Span<char> buffer = stackalloc char[MaxAsciiTokenLength];
        _asciiToken.CopyTo(0, buffer, len);
        ReadOnlySpan<char> token = buffer[..len];

        if (token.IndexOf("://", StringComparison.Ordinal) >= 0)
        {
            return true;
        }

        if (!_asciiTokenTruncated)
        {
            if (IsUriSchemeWithColon(token))
            {
                return true;
            }

            if (len >= 4 && token[..4].Equals("www.", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (len >= 3 && char.IsAsciiLetter(token[0]) && token[1] == ':' && (token[2] == '\\' || token[2] == '/'))
            {
                return true;
            }
        }

        return token.IndexOf('@') >= 1;
    }

    private bool IsWindowsDriveColonCurrentToken() =>
        !_asciiTokenTruncated
        && _asciiToken.Length == 2
        && char.IsAsciiLetter(_asciiToken[0])
        && _asciiToken[1] == ':';

    private static bool IsUriSchemeToken(ReadOnlySpan<char> token) =>
        token.Equals("http", StringComparison.OrdinalIgnoreCase)
        || token.Equals("https", StringComparison.OrdinalIgnoreCase)
        || token.Equals("ftp", StringComparison.OrdinalIgnoreCase);

    private static bool IsUriSchemeWithColon(ReadOnlySpan<char> token) =>
        token.Equals("http:", StringComparison.OrdinalIgnoreCase)
        || token.Equals("https:", StringComparison.OrdinalIgnoreCase)
        || token.Equals("ftp:", StringComparison.OrdinalIgnoreCase);

    private static bool IsSingleAsciiLetter(ReadOnlySpan<char> token) =>
        token.Length == 1 && char.IsAsciiLetter(token[0]);

    private static bool IsWindowsDriveColon(ReadOnlySpan<char> token) =>
        token.Length == 2 && char.IsAsciiLetter(token[0]) && token[1] == ':';

    private static bool IsWwwPrefix(ReadOnlySpan<char> token) =>
        token.Equals("www", StringComparison.OrdinalIgnoreCase);

    private static bool IsAsciiContextPunctuation(char ch) =>
        ch is '.' or ',' or ':' or '?' or '_' or '\\' or '/';
}
