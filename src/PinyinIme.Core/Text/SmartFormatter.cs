using System.Globalization;
using System.Text;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Text;

/// <summary>
/// Formats dates, times, numbers, Chinese lowercase/financial numerals, RMB/VND currencies,
/// and safe arithmetic expressions into <see cref="MatchKind.Utility"/> candidates.
/// </summary>
public sealed class SmartFormatter
{
    private const long MaxSupportedInteger = 999_999_999_999L;
    private const int MaxFractionalDigits = 6;
    private const int MaxMathRecursionDepth = 32;

    private const string CalendarDigits = "〇一二三四五六七八九";
    private const string LowercaseDigits = "零一二三四五六七八九";
    private const string SimplifiedFinancialDigits = "零壹贰叁肆伍陆柒捌玖";
    private const string TraditionalFinancialDigits = "零壹貳參肆伍陸柒捌玖";
    private const string LowercaseSectionUnits = "千百十";
    private const string FinancialSectionUnits = "仟佰拾";

    private static readonly string[] ChineseWeekdays =
    [
        "星期日",
        "星期一",
        "星期二",
        "星期三",
        "星期四",
        "星期五",
        "星期六"
    ];

    private static readonly decimal[] PowersOfTen =
    [
        1m,
        10m,
        100m,
        1_000m,
        10_000m,
        100_000m,
        1_000_000m
    ];

    /// <summary>
    /// Formats a utility command body into candidate suggestions for dates, times,
    /// numbers/currency, and/or safe arithmetic results.
    /// </summary>
    public IReadOnlyList<Candidate> Format(
        string body,
        DateTimeOffset now,
        ChineseScriptMode scriptMode)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return Array.Empty<Candidate>();
        }

        var trimmed = body.Trim();
        var pinyinPlain = trimmed.ToLowerInvariant();
        var isTraditional = scriptMode == ChineseScriptMode.Traditional;
        var collector = new CandidateCollector();

        if (IsCurrentDateKeyword(pinyinPlain))
        {
            var today = new DateOnly(now.Year, now.Month, now.Day);
            AddDateCandidates(ref collector, today, pinyinPlain, includeIso: true);
            return collector.Build();
        }

        if (IsCurrentTimeKeyword(pinyinPlain))
        {
            AddTimeCandidates(ref collector, now, pinyinPlain, isTraditional);
            return collector.Build();
        }

        if (TryParseExplicitDate(trimmed.AsSpan(), out var explicitDate))
        {
            AddDateCandidates(ref collector, explicitDate, pinyinPlain, includeIso: false);
        }

        if (TryParsePlainNumber(trimmed, out var intPart, out var fractionDigits, out var numericValue))
        {
            AddNumberAndCurrencyCandidates(
                ref collector,
                trimmed,
                pinyinPlain,
                intPart,
                fractionDigits,
                numericValue,
                isTraditional);
            return collector.Build();
        }

        if (TryEvaluateArithmetic(trimmed, out var mathResult, out var compactExpression)
            && TryFormatMathResult(mathResult, out var roundedResult, out var resultText))
        {
            AddArithmeticCandidates(
                ref collector,
                pinyinPlain,
                compactExpression,
                roundedResult,
                resultText,
                isTraditional);
        }

        return collector.Build();
    }

    /// <summary>
    /// Returns concise date and time quick hints when the utility input buffer is empty.
    /// </summary>
    public IReadOnlyList<Candidate> FormatDefaultHints(
        DateTimeOffset now,
        ChineseScriptMode scriptMode)
    {
        var today = new DateOnly(now.Year, now.Month, now.Day);
        var isTraditional = scriptMode == ChineseScriptMode.Traditional;
        var collector = new CandidateCollector();

        collector.Add(FormatChineseNumericDate(today), "rq", "Ngày", "Ngày tiếng Trung");
        collector.Add(FormatIsoDate(today), "date", "Ngày", "ISO 8601");
        collector.Add(FormatTime24Hour(now), "sj", "Giờ", "24 giờ");
        collector.Add(FormatChineseTime24Hour(now, isTraditional), "time", "Giờ", "Tiếng Trung 24h");

        return collector.Build();
    }

    private static bool IsCurrentDateKeyword(string lowered) =>
        lowered is "rq" or "date" or "ngay" or "today";

    private static bool IsCurrentTimeKeyword(string lowered) =>
        lowered is "sj" or "time" or "gio" or "now";

    private static void AddDateCandidates(
        ref CandidateCollector collector,
        DateOnly date,
        string pinyinPlain,
        bool includeIso)
    {
        var chineseDate = FormatChineseNumericDate(date);
        collector.Add(chineseDate, pinyinPlain, "Ngày", "Ngày tiếng Trung");
        collector.Add(FormatChineseCalendarDate(date), pinyinPlain, "Ngày", "Chữ Hán");
        collector.Add($"{chineseDate} {ChineseWeekdays[(int)date.DayOfWeek]}", pinyinPlain, "Ngày", "Kèm thứ");

        if (includeIso)
        {
            collector.Add(FormatIsoDate(date), pinyinPlain, "Ngày", "ISO 8601");
        }

        collector.Add(FormatVietnameseDate(date), pinyinPlain, "Ngày", "Định dạng Việt Nam");
    }

    private static void AddTimeCandidates(
        ref CandidateCollector collector,
        DateTimeOffset now,
        string pinyinPlain,
        bool isTraditional)
    {
        collector.Add(FormatTime24Hour(now), pinyinPlain, "Giờ", "24 giờ");
        collector.Add(FormatTimeWithSeconds(now), pinyinPlain, "Giờ", "Kèm giây");
        collector.Add(FormatChineseTime24Hour(now, isTraditional), pinyinPlain, "Giờ", "Tiếng Trung 24h");
        collector.Add(FormatChineseTime12Hour(now, isTraditional), pinyinPlain, "Giờ", "Tiếng Trung 12h");
    }

    private static void AddNumberAndCurrencyCandidates(
        ref CandidateCollector collector,
        string rawNumber,
        string pinyinPlain,
        long intPart,
        string? fractionDigits,
        decimal numericValue,
        bool isTraditional)
    {
        var lowercaseChinese = FormatChineseLowercaseNumber(intPart, fractionDigits, isTraditional);
        collector.Add(lowercaseChinese, pinyinPlain, "Số Hán", "Chữ Hán thường (小写)");

        if (TryFormatChineseCurrency(numericValue, isTraditional, out var financialChinese))
        {
            collector.Add(financialChinese, pinyinPlain, "Tài chính", "Chữ Hán tài chính (大写)");
        }

        collector.Add(FormatRmb(intPart, fractionDigits is not null, numericValue), pinyinPlain, "Tiền tệ", "Nhân dân tệ (RMB)");
        collector.Add(FormatVnd(intPart, fractionDigits), pinyinPlain, "Tiền tệ", "Việt Nam Đồng (VND)");

        if (intPart >= 1000)
        {
            collector.Add(FormatGroupedStandard(intPart, fractionDigits), pinyinPlain, "Số", "Chuẩn quốc tế");
        }

        if (fractionDigits is null && rawNumber.Length == 4)
        {
            collector.Add(FormatCalendarDigits(rawNumber), pinyinPlain, "Số Hán", "Đọc từng chữ số");
        }
    }

    private static void AddArithmeticCandidates(
        ref CandidateCollector collector,
        string pinyinPlain,
        string compactExpression,
        decimal roundedResult,
        string resultText,
        bool isTraditional)
    {
        collector.Add(resultText, pinyinPlain, "Tính nhanh", "Kết quả phép tính");
        collector.Add($"{compactExpression}={resultText}", pinyinPlain, "Tính nhanh", "Biểu thức & kết quả");

        if (roundedResult >= 0m)
        {
            var integerDecimal = decimal.Truncate(roundedResult);
            if (integerDecimal <= MaxSupportedInteger)
            {
                var dotIndex = resultText.IndexOf('.');
                var fracDigits = dotIndex >= 0 ? resultText[(dotIndex + 1)..] : null;
                var chineseReading = FormatChineseLowercaseNumber((long)integerDecimal, fracDigits, isTraditional);
                collector.Add(chineseReading, pinyinPlain, "Số Hán", "Đọc kết quả bằng chữ Hán");
            }
        }
    }

    private static string FormatChineseNumericDate(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Year}年{date.Month}月{date.Day}日");

    private static string FormatIsoDate(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}");

    private static string FormatVietnameseDate(DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Day:D2}/{date.Month:D2}/{date.Year:D4}");

    private static string FormatChineseCalendarDate(DateOnly date)
    {
        var sb = new StringBuilder(16);
        var yearText = date.Year.ToString("D4", CultureInfo.InvariantCulture);
        foreach (var ch in yearText)
        {
            sb.Append(CalendarDigits[ch - '0']);
        }

        sb.Append('年');
        AppendCalendarSmallNumber(sb, date.Month);
        sb.Append('月');
        AppendCalendarSmallNumber(sb, date.Day);
        sb.Append('日');
        return sb.ToString();
    }

    private static void AppendCalendarSmallNumber(StringBuilder sb, int value)
    {
        if (value < 10)
        {
            sb.Append(CalendarDigits[value]);
            return;
        }

        var tens = value / 10;
        var ones = value % 10;

        if (tens > 1)
        {
            sb.Append(CalendarDigits[tens]);
        }

        sb.Append('十');
        if (ones > 0)
        {
            sb.Append(CalendarDigits[ones]);
        }
    }

    private static string FormatCalendarDigits(string digits)
    {
        var chars = new char[digits.Length];
        for (var i = 0; i < digits.Length; i++)
        {
            chars[i] = CalendarDigits[digits[i] - '0'];
        }

        return new string(chars);
    }

    private static string FormatTime24Hour(DateTimeOffset now) =>
        string.Create(CultureInfo.InvariantCulture, $"{now.Hour:D2}:{now.Minute:D2}");

    private static string FormatTimeWithSeconds(DateTimeOffset now) =>
        string.Create(CultureInfo.InvariantCulture, $"{now.Hour:D2}:{now.Minute:D2}:{now.Second:D2}");

    private static string FormatChineseTime24Hour(DateTimeOffset now, bool isTraditional)
    {
        var hourUnit = isTraditional ? '時' : '时';
        return string.Create(CultureInfo.InvariantCulture, $"{now.Hour:D2}{hourUnit}{now.Minute:D2}分");
    }

    private static string FormatChineseTime12Hour(DateTimeOffset now, bool isTraditional)
    {
        var period = now.Hour < 12 ? "上午" : "下午";
        var hour12 = now.Hour % 12;
        if (hour12 == 0)
        {
            hour12 = 12;
        }

        var dotChar = isTraditional ? '點' : '点';
        return string.Create(CultureInfo.InvariantCulture, $"{period}{hour12}{dotChar}{now.Minute:D2}分");
    }

    private static bool TryParseExplicitDate(ReadOnlySpan<char> text, out DateOnly date)
    {
        date = default;

        if (text.Length is < 8 or > 10)
        {
            return false;
        }

        var sep = text[4];
        if (sep is not ('.' or '-' or '/'))
        {
            return false;
        }

        if (!TryParseAsciiUnsignedInt(text[..4], out var year) || year is < 1000 or > 9999)
        {
            return false;
        }

        var rest = text[5..];
        var secondSepIndex = rest.IndexOf(sep);
        if (secondSepIndex is not (1 or 2))
        {
            return false;
        }

        var monthSpan = rest[..secondSepIndex];
        var daySpan = rest[(secondSepIndex + 1)..];
        if (daySpan.Length is not (1 or 2))
        {
            return false;
        }

        if (!TryParseAsciiUnsignedInt(monthSpan, out var month)
            || !TryParseAsciiUnsignedInt(daySpan, out var day))
        {
            return false;
        }

        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateOnly(year, month, day);
        return true;
    }

    private static bool TryParseAsciiUnsignedInt(ReadOnlySpan<char> span, out int value)
    {
        value = 0;
        if (span.IsEmpty)
        {
            return false;
        }

        for (var i = 0; i < span.Length; i++)
        {
            var ch = span[i];
            if (ch is < '0' or > '9')
            {
                return false;
            }

            value = (value * 10) + (ch - '0');
        }

        return true;
    }

    private static bool TryParsePlainNumber(
        string text,
        out long intPart,
        out string? fractionDigits,
        out decimal numericValue)
    {
        intPart = 0;
        fractionDigits = null;
        numericValue = 0m;

        var dotIndex = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is >= '0' and <= '9')
            {
                continue;
            }

            if (ch == '.' && dotIndex < 0)
            {
                dotIndex = i;
                continue;
            }

            return false;
        }

        if (dotIndex == 0 || dotIndex == text.Length - 1)
        {
            return false;
        }

        var intSpan = dotIndex < 0 ? text.AsSpan() : text.AsSpan(0, dotIndex);
        var fracSpan = dotIndex < 0 ? ReadOnlySpan<char>.Empty : text.AsSpan(dotIndex + 1);

        if (intSpan.IsEmpty || fracSpan.Length > MaxFractionalDigits)
        {
            return false;
        }

        if (!long.TryParse(intSpan, NumberStyles.None, CultureInfo.InvariantCulture, out intPart)
            || intPart < 0
            || intPart > MaxSupportedInteger)
        {
            return false;
        }

        if (fracSpan.IsEmpty)
        {
            numericValue = intPart;
            return true;
        }

        if (!TryParseAsciiUnsignedInt(fracSpan, out var fracInt))
        {
            return false;
        }

        fractionDigits = text[(dotIndex + 1)..];
        numericValue = intPart + (fracInt / PowersOfTen[fracSpan.Length]);
        return true;
    }

    private static string FormatChineseLowercaseNumber(long intPart, string? fractionDigits, bool isTraditional)
    {
        var sb = new StringBuilder(32);
        sb.Append(ConvertIntegerToChinese(intPart, financial: false, isTraditional));

        if (!string.IsNullOrEmpty(fractionDigits))
        {
            sb.Append(isTraditional ? '點' : '点');
            foreach (var ch in fractionDigits)
            {
                sb.Append(LowercaseDigits[ch - '0']);
            }
        }

        return sb.ToString();
    }

    private static string ConvertIntegerToChinese(long value, bool financial, bool isTraditional)
    {
        if (value == 0)
        {
            return "零";
        }

        var digits = financial
            ? (isTraditional ? TraditionalFinancialDigits : SimplifiedFinancialDigits)
            : LowercaseDigits;
        var sectionUnits = financial ? FinancialSectionUnits : LowercaseSectionUnits;
        var wanUnit = isTraditional ? '萬' : '万';
        var yiUnit = isTraditional ? '億' : '亿';

        var yi = (int)(value / 100_000_000L);
        var wan = (int)((value / 10_000L) % 10_000L);
        var ones = (int)(value % 10_000L);

        var sb = new StringBuilder(32);

        if (yi > 0)
        {
            AppendSection(sb, yi, omitLeadingOneForTens: !financial, digits, sectionUnits);
            sb.Append(yiUnit);
        }

        if (wan > 0)
        {
            if (yi > 0 && wan < 1000)
            {
                sb.Append('零');
            }

            AppendSection(sb, wan, omitLeadingOneForTens: !financial && yi == 0, digits, sectionUnits);
            sb.Append(wanUnit);
        }

        if (ones > 0)
        {
            if ((yi > 0 && wan == 0) || ((yi > 0 || wan > 0) && ones < 1000))
            {
                sb.Append('零');
            }

            AppendSection(sb, ones, omitLeadingOneForTens: !financial && yi == 0 && wan == 0, digits, sectionUnits);
        }

        return sb.ToString();
    }

    private static void AppendSection(
        StringBuilder sb,
        int section,
        bool omitLeadingOneForTens,
        string digits,
        string sectionUnits)
    {
        Span<int> placeDigits =
        [
            section / 1000,
            (section / 100) % 10,
            (section / 10) % 10,
            section % 10
        ];

        var started = false;
        var pendingZero = false;

        for (var i = 0; i < 4; i++)
        {
            var d = placeDigits[i];
            if (d == 0)
            {
                if (started)
                {
                    pendingZero = true;
                }

                continue;
            }

            if (pendingZero)
            {
                sb.Append('零');
                pendingZero = false;
            }

            if (i == 2 && d == 1 && !started && omitLeadingOneForTens)
            {
                sb.Append(sectionUnits[2]);
            }
            else
            {
                sb.Append(digits[d]);
                if (i < 3)
                {
                    sb.Append(sectionUnits[i]);
                }
            }

            started = true;
        }
    }

    private static bool TryFormatChineseCurrency(decimal amount, bool isTraditional, out string formatted)
    {
        var rounded = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        if (rounded < 0m || rounded >= 1_000_000_000_000m)
        {
            formatted = string.Empty;
            return false;
        }

        var totalFen = (long)decimal.Truncate(rounded * 100m);
        var intPart = totalFen / 100L;
        var jiao = (int)((totalFen / 10L) % 10L);
        var fen = (int)(totalFen % 10L);

        var digits = isTraditional ? TraditionalFinancialDigits : SimplifiedFinancialDigits;
        var yuanUnit = isTraditional ? '圓' : '元';

        if (jiao == 0 && fen == 0)
        {
            formatted = $"{ConvertIntegerToChinese(intPart, financial: true, isTraditional)}{yuanUnit}整";
            return true;
        }

        if (intPart == 0)
        {
            if (jiao > 0 && fen == 0)
            {
                formatted = $"{digits[jiao]}角整";
            }
            else if (jiao == 0)
            {
                formatted = $"{digits[fen]}分";
            }
            else
            {
                formatted = $"{digits[jiao]}角{digits[fen]}分";
            }

            return true;
        }

        var intText = ConvertIntegerToChinese(intPart, financial: true, isTraditional);
        if (jiao > 0 && fen == 0)
        {
            formatted = $"{intText}{yuanUnit}{digits[jiao]}角整";
        }
        else if (jiao == 0)
        {
            formatted = $"{intText}{yuanUnit}零{digits[fen]}分";
        }
        else
        {
            formatted = $"{intText}{yuanUnit}{digits[jiao]}角{digits[fen]}分";
        }

        return true;
    }

    private static string FormatGroupedStandard(long intPart, string? fractionDigits)
    {
        var groupedInt = intPart.ToString("#,##0", CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(fractionDigits)
            ? groupedInt
            : $"{groupedInt}.{fractionDigits}";
    }

    private static string FormatRmb(long intPart, bool hasFraction, decimal numericValue)
    {
        if (!hasFraction)
        {
            return $"¥{intPart.ToString("#,##0", CultureInfo.InvariantCulture)}";
        }

        var rounded = Math.Round(numericValue, 2, MidpointRounding.AwayFromZero);
        return $"¥{rounded.ToString("#,##0.00", CultureInfo.InvariantCulture)}";
    }

    private static string FormatVnd(long intPart, string? fractionDigits)
    {
        var groupedInt = intPart.ToString("#,##0", CultureInfo.InvariantCulture).Replace(',', '.');
        var trimmedFraction = fractionDigits?.TrimEnd('0');

        return string.IsNullOrEmpty(trimmedFraction)
            ? $"{groupedInt} ₫"
            : $"{groupedInt},{trimmedFraction} ₫";
    }

    private static bool TryEvaluateArithmetic(string trimmed, out decimal result, out string compactExpression)
    {
        result = 0m;
        compactExpression = string.Empty;

        var hasOperator = false;
        var hasSpace = false;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (ch is (>= '0' and <= '9') or '.' or '(' or ')')
            {
                continue;
            }

            if (ch is '+' or '-' or '*' or '/')
            {
                hasOperator = true;
                continue;
            }

            if (ch == ' ')
            {
                hasSpace = true;
                continue;
            }

            return false;
        }

        if (!hasOperator)
        {
            return false;
        }

        try
        {
            var parser = new ArithmeticParser(trimmed.AsSpan());
            if (!parser.TryParseRoot(out result))
            {
                return false;
            }
        }
        catch (OverflowException)
        {
            result = 0m;
            return false;
        }
        catch (DivideByZeroException)
        {
            result = 0m;
            return false;
        }

        if (result == 0m)
        {
            result = 0m;
        }

        if (!hasSpace)
        {
            compactExpression = trimmed;
        }
        else
        {
            var sb = new StringBuilder(trimmed.Length);
            for (var i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] != ' ')
                {
                    sb.Append(trimmed[i]);
                }
            }

            compactExpression = sb.ToString();
        }

        return true;
    }

    private static bool TryFormatMathResult(decimal rawResult, out decimal roundedResult, out string formattedText)
    {
        try
        {
            roundedResult = Math.Round(rawResult, MaxFractionalDigits, MidpointRounding.AwayFromZero);
            if (roundedResult == 0m)
            {
                roundedResult = 0m;
            }

            formattedText = roundedResult.ToString("0.######", CultureInfo.InvariantCulture);
            return true;
        }
        catch (OverflowException)
        {
            roundedResult = 0m;
            formattedText = string.Empty;
            return false;
        }
    }

    private struct CandidateCollector
    {
        private List<Candidate>? _items;
        private HashSet<string>? _seen;
        private double _nextScore;

        public void Add(string displayText, string pinyinPlain, string badge, string meaningVi)
        {
            if (string.IsNullOrEmpty(displayText))
            {
                return;
            }

            _seen ??= new HashSet<string>(StringComparer.Ordinal);
            if (!_seen.Add(displayText))
            {
                return;
            }

            if (_items is null)
            {
                _items = new List<Candidate>(8);
                _nextScore = 100.0;
            }

            _items.Add(new Candidate(
                SimplifiedText: displayText,
                DisplayText: displayText,
                PinyinPlain: pinyinPlain,
                PinyinTone: badge,
                HanViet: string.Empty,
                MeaningVi: meaningVi,
                ConsumedSyllables: 1,
                Score: _nextScore,
                Kind: MatchKind.Utility));

            _nextScore -= 1.0;
        }

        public readonly IReadOnlyList<Candidate> Build() =>
            _items is null ? Array.Empty<Candidate>() : _items;
    }

    private ref struct ArithmeticParser(ReadOnlySpan<char> input)
    {
        private readonly ReadOnlySpan<char> _input = input;
        private int _position;
        private int _depth;
        private bool _hasBinaryOperator;

        public bool TryParseRoot(out decimal value)
        {
            if (!TryParseExpression(out value))
            {
                return false;
            }

            SkipSpaces();
            return _position == _input.Length && _hasBinaryOperator;
        }

        private bool TryParseExpression(out decimal value)
        {
            value = 0m;
            if (_depth >= MaxMathRecursionDepth)
            {
                return false;
            }

            _depth++;
            try
            {
                if (!TryParseSignedTerm(out value))
                {
                    return false;
                }

                while (true)
                {
                    SkipSpaces();
                    if (_position >= _input.Length)
                    {
                        break;
                    }

                    var op = _input[_position];
                    if (op is not ('+' or '-'))
                    {
                        break;
                    }

                    _position++;
                    _hasBinaryOperator = true;

                    if (!TryParseTerm(out var rhs))
                    {
                        return false;
                    }

                    checked
                    {
                        value = op == '+' ? value + rhs : value - rhs;
                    }
                }

                return true;
            }
            finally
            {
                _depth--;
            }
        }

        private bool TryParseSignedTerm(out decimal value)
        {
            SkipSpaces();
            if (_position < _input.Length && _input[_position] == '-')
            {
                _position++;
                if (!TryParseTerm(out var termValue))
                {
                    value = 0m;
                    return false;
                }

                checked
                {
                    value = -termValue;
                }

                return true;
            }

            return TryParseTerm(out value);
        }

        private bool TryParseTerm(out decimal value)
        {
            if (!TryParseFactor(out value))
            {
                return false;
            }

            while (true)
            {
                SkipSpaces();
                if (_position >= _input.Length)
                {
                    break;
                }

                var op = _input[_position];
                if (op is not ('*' or '/'))
                {
                    break;
                }

                _position++;
                _hasBinaryOperator = true;

                if (!TryParseFactor(out var rhs))
                {
                    return false;
                }

                if (op == '/')
                {
                    if (rhs == 0m)
                    {
                        return false;
                    }

                    checked
                    {
                        value /= rhs;
                    }
                }
                else
                {
                    checked
                    {
                        value *= rhs;
                    }
                }
            }

            return true;
        }

        private bool TryParseFactor(out decimal value)
        {
            SkipSpaces();
            if (_position >= _input.Length)
            {
                value = 0m;
                return false;
            }

            if (_input[_position] == '(')
            {
                _position++;
                if (!TryParseExpression(out value))
                {
                    return false;
                }

                SkipSpaces();
                if (_position >= _input.Length || _input[_position] != ')')
                {
                    return false;
                }

                _position++;
                return true;
            }

            return TryParseNumber(out value);
        }

        private bool TryParseNumber(out decimal value)
        {
            SkipSpaces();
            var start = _position;

            while (_position < _input.Length && _input[_position] is >= '0' and <= '9')
            {
                _position++;
            }

            if (_position == start)
            {
                value = 0m;
                return false;
            }

            if (_position < _input.Length && _input[_position] == '.')
            {
                _position++;
                var fracStart = _position;
                while (_position < _input.Length && _input[_position] is >= '0' and <= '9')
                {
                    _position++;
                }

                if (_position == fracStart || (_position < _input.Length && _input[_position] == '.'))
                {
                    value = 0m;
                    return false;
                }
            }

            return decimal.TryParse(
                _input[start.._position],
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out value);
        }

        private void SkipSpaces()
        {
            while (_position < _input.Length && _input[_position] == ' ')
            {
                _position++;
            }
        }
    }
}
