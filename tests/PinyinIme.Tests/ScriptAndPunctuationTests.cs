using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class ScriptAndPunctuationTests
{
    // -------------------------------------------------------------------------
    // ScriptConverter
    // -------------------------------------------------------------------------

    [Fact]
    public void ScriptConverter_SimplifiedMode_ReturnsInputUnchanged()
    {
        IScriptConverter converter = new ScriptConverter();

        const string hair = "头发";
        const string discover = "发现";
        const string convertPhrase = "汉字转换";
        const string ascii = "Hello 123";

        Assert.Same(hair, converter.Convert(hair, ChineseScriptMode.Simplified));
        Assert.Same(discover, converter.Convert(discover, ChineseScriptMode.Simplified));
        Assert.Same(convertPhrase, converter.Convert(convertPhrase, ChineseScriptMode.Simplified));
        Assert.Same(ascii, converter.Convert(ascii, ChineseScriptMode.Simplified));
    }

    [Theory]
    [InlineData("头发", "頭髮")]
    [InlineData("发现", "發現")]
    [InlineData("汉字转换", "漢字轉換")]
    [InlineData("Hello 头发 123", "Hello 頭髮 123")]
    [InlineData("“汉字”", "“漢字”")]
    public void ScriptConverter_TraditionalMode_ConvertsContextAwareUsingOpenCcS2T(string input, string expected)
    {
        IScriptConverter converter = new ScriptConverter();

        var actual = converter.Convert(input, ChineseScriptMode.Traditional);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(ChineseScriptMode.Simplified)]
    [InlineData(ChineseScriptMode.Traditional)]
    public void ScriptConverter_EmptyOrNullInput_ReturnsEmptySafely(ChineseScriptMode mode)
    {
        IScriptConverter converter = new ScriptConverter();

        Assert.Equal(string.Empty, converter.Convert(string.Empty, mode));
        Assert.Equal(string.Empty, converter.Convert(null!, mode));
    }

    [Fact]
    public void ScriptConverter_TraditionalMode_IsThreadSafeUnderConcurrentCalls()
    {
        IScriptConverter converter = new ScriptConverter();
        var pairs = new (string Input, string Expected)[]
        {
            ("头发", "頭髮"),
            ("发现", "發現"),
            ("汉字转换", "漢字轉換")
        };

        var results = new string[120];
        Parallel.For(0, results.Length, i =>
        {
            var pair = pairs[i % pairs.Length];
            results[i] = converter.Convert(pair.Input, ChineseScriptMode.Traditional);
        });

        for (var i = 0; i < results.Length; i++)
        {
            Assert.Equal(pairs[i % pairs.Length].Expected, results[i]);
        }
    }

    // -------------------------------------------------------------------------
    // PunctuationMapper — static mappings
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(',', "，")]
    [InlineData('.', "。")]
    [InlineData('?', "？")]
    [InlineData('!', "！")]
    [InlineData(':', "：")]
    [InlineData(';', "；")]
    [InlineData('\\', "、")]
    [InlineData('(', "（")]
    [InlineData(')', "）")]
    [InlineData('[', "【")]
    [InlineData(']', "】")]
    [InlineData('<', "《")]
    [InlineData('>', "》")]
    [InlineData('^', "……")]
    [InlineData('_', "——")]
    public void PunctuationMapper_StaticMappings_MapToChineseFullWidthPunctuation(char input, string expected)
    {
        var mapper = new PunctuationMapper();

        Assert.Equal(expected, mapper.TryMap(input, chinesePunctuationEnabled: true, isComposing: false));
        Assert.Equal(expected, mapper.TryMap(input, chinesePunctuationEnabled: true, isComposing: true));
    }

    // -------------------------------------------------------------------------
    // PunctuationMapper — quotes
    // -------------------------------------------------------------------------

    [Fact]
    public void PunctuationMapper_DoubleQuote_AlternatesOpeningAndClosing()
    {
        var mapper = new PunctuationMapper();

        Assert.Equal("\u201C", mapper.TryMap('"', chinesePunctuationEnabled: true, isComposing: false)); // “
        Assert.Equal("\u201D", mapper.TryMap('"', chinesePunctuationEnabled: true, isComposing: false)); // ”
        Assert.Equal("\u201C", mapper.TryMap('"', chinesePunctuationEnabled: true, isComposing: true));  // “
        Assert.Equal("\u201D", mapper.TryMap('"', chinesePunctuationEnabled: true, isComposing: true));  // ”
    }

    [Fact]
    public void PunctuationMapper_SingleQuote_AlternatesWhenNotComposingAndReturnsNullWhenComposing()
    {
        var mapper = new PunctuationMapper();

        // While composing, apostrophe is syllable separator (xi'an) and must not advance quote state.
        Assert.Null(mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: true));

        Assert.Equal("\u2018", mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: false)); // ‘
        Assert.Null(mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: true));
        Assert.Equal("\u2019", mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: false)); // ’
        Assert.Equal("\u2018", mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: false)); // ‘
    }

    // -------------------------------------------------------------------------
    // PunctuationMapper — control keys & unmapped characters
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData('-')]
    [InlineData('=')]
    [InlineData('a')]
    [InlineData('Z')]
    [InlineData('0')]
    [InlineData('9')]
    [InlineData(' ')]
    [InlineData('/')]
    [InlineData('+')]
    [InlineData('@')]
    public void PunctuationMapper_ControlKeysAndUnmappedChars_AlwaysReturnNull(char input)
    {
        var mapper = new PunctuationMapper();

        Assert.Null(mapper.TryMap(input, chinesePunctuationEnabled: true, isComposing: false));
        Assert.Null(mapper.TryMap(input, chinesePunctuationEnabled: true, isComposing: true));
    }

    // -------------------------------------------------------------------------
    // PunctuationMapper — IsComposingAutoCommitPunctuation
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(',', true)]
    [InlineData('.', true)]
    [InlineData('?', true)]
    [InlineData('!', true)]
    [InlineData(';', true)]
    [InlineData(':', true)]
    [InlineData('\\', true)]
    [InlineData('(', true)]
    [InlineData(')', true)]
    [InlineData('[', true)]
    [InlineData(']', true)]
    [InlineData('<', true)]
    [InlineData('>', true)]
    [InlineData('"', true)]
    [InlineData('^', true)]
    [InlineData('_', true)]
    [InlineData('\'', false)]
    [InlineData('-', false)]
    [InlineData('=', false)]
    [InlineData('a', false)]
    [InlineData('Z', false)]
    [InlineData('0', false)]
    [InlineData('9', false)]
    [InlineData(' ', false)]
    [InlineData('/', false)]
    public void PunctuationMapper_IsComposingAutoCommitPunctuation_ClassifiesCharactersCorrectly(char ch, bool expected)
    {
        var mapper = new PunctuationMapper();

        Assert.Equal(expected, mapper.IsComposingAutoCommitPunctuation(ch));
    }

    // -------------------------------------------------------------------------
    // PunctuationMapper — decimal / numeric separator rule
    // -------------------------------------------------------------------------

    [Fact]
    public void PunctuationMapper_DecimalAndThousandsSeparator_PreservesAsciiAfterDigit()
    {
        var mapper = new PunctuationMapper();

        // Typing "3.14"
        mapper.NotifyDigitOrAsciiChar('3');
        Assert.Equal(".", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));
        // _lastWasDigit was cleared by mapping '.'
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));

        mapper.NotifyDigitOrAsciiChar('1');
        mapper.NotifyDigitOrAsciiChar('4');
        Assert.Equal(".", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));

        // Typing "1,000"
        mapper.NotifyDigitOrAsciiChar('1');
        Assert.Equal(",", mapper.TryMap(',', chinesePunctuationEnabled: true, isComposing: false));
        // _lastWasDigit cleared after ','
        Assert.Equal("，", mapper.TryMap(',', chinesePunctuationEnabled: true, isComposing: false));

        // Non-digit ASCII clears digit state
        mapper.NotifyDigitOrAsciiChar('9');
        mapper.NotifyDigitOrAsciiChar('a');
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));
    }

    [Fact]
    public void PunctuationMapper_NotifyCommittedText_UpdatesDigitStateFromLastChar()
    {
        var mapper = new PunctuationMapper();

        mapper.NotifyCommittedText("你好");
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));
        Assert.Equal("，", mapper.TryMap(',', chinesePunctuationEnabled: true, isComposing: false));

        mapper.NotifyCommittedText("2026");
        Assert.Equal(".", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));

        mapper.NotifyCommittedText("第1");
        Assert.Equal(",", mapper.TryMap(',', chinesePunctuationEnabled: true, isComposing: false));

        mapper.NotifyDigitOrAsciiChar('5');
        mapper.NotifyCommittedText(string.Empty);
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));

        mapper.NotifyDigitOrAsciiChar('5');
        mapper.NotifyCommittedText(null!);
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));
    }

    [Fact]
    public void PunctuationMapper_WhileComposing_DotAndCommaMapToChineseAndClearDigitState()
    {
        var mapper = new PunctuationMapper();

        mapper.NotifyDigitOrAsciiChar('3');
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: true));
        // Digit state should now be cleared
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));

        mapper.NotifyDigitOrAsciiChar('1');
        Assert.Equal("，", mapper.TryMap(',', chinesePunctuationEnabled: true, isComposing: true));
        Assert.Equal("，", mapper.TryMap(',', chinesePunctuationEnabled: true, isComposing: false));
    }

    [Fact]
    public void PunctuationMapper_MappingOtherChinesePunctuation_ClearsDigitState()
    {
        var mapper = new PunctuationMapper();

        mapper.NotifyDigitOrAsciiChar('5');
        Assert.Equal("！", mapper.TryMap('!', chinesePunctuationEnabled: true, isComposing: false));
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));
    }

    // -------------------------------------------------------------------------
    // PunctuationMapper — disabled & ResetState
    // -------------------------------------------------------------------------

    [Fact]
    public void PunctuationMapper_Disabled_ReturnsNullWithoutMutatingQuoteOrDigitState()
    {
        var mapper = new PunctuationMapper();

        mapper.NotifyDigitOrAsciiChar('3');
        Assert.Null(mapper.TryMap('.', chinesePunctuationEnabled: false, isComposing: false));
        Assert.Null(mapper.TryMap(',', chinesePunctuationEnabled: false, isComposing: false));
        Assert.Null(mapper.TryMap('"', chinesePunctuationEnabled: false, isComposing: false));
        Assert.Null(mapper.TryMap('\'', chinesePunctuationEnabled: false, isComposing: false));

        // State was preserved while disabled: digit still active and quotes still start at opening quote
        Assert.Equal(".", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));
        Assert.Equal("\u201C", mapper.TryMap('"', chinesePunctuationEnabled: true, isComposing: false));
        Assert.Equal("\u2018", mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: false));
    }

    [Fact]
    public void PunctuationMapper_ResetState_ResetsQuoteAlternationAndDigitState()
    {
        var mapper = new PunctuationMapper();

        Assert.Equal("\u201C", mapper.TryMap('"', chinesePunctuationEnabled: true, isComposing: false)); // “
        Assert.Equal("\u2018", mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: false)); // ‘
        mapper.NotifyDigitOrAsciiChar('8');

        mapper.ResetState();

        Assert.Equal("\u201C", mapper.TryMap('"', chinesePunctuationEnabled: true, isComposing: false)); // back to opening “
        Assert.Equal("\u2018", mapper.TryMap('\'', chinesePunctuationEnabled: true, isComposing: false)); // back to opening ‘
        Assert.Equal("。", mapper.TryMap('.', chinesePunctuationEnabled: true, isComposing: false));     // digit state cleared
    }
}
