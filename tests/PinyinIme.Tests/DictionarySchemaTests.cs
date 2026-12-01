using Microsoft.Data.Sqlite;
using PinyinIme.Core.Models;
using Xunit;

namespace PinyinIme.Tests;

public sealed class DictionarySchemaTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "pinyin.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Cannot locate repo root containing pinyin.sln.");
    }

    [Fact]
    public void CompiledDictionary_ExistsWithRequiredTablesIndexesAndCoreEntries()
    {
        var dbPath = Path.Combine(FindRepoRoot(), "data", "pinyin_dict.db");
        Assert.True(File.Exists(dbPath), $"Expected compiled dictionary at {dbPath}");

        using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        conn.Open();

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var tblCmd = conn.CreateCommand())
        {
            tblCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            using var r = tblCmd.ExecuteReader();
            while (r.Read())
            {
                tables.Add(r.GetString(0));
            }
        }

        Assert.Contains("entries", tables);
        Assert.Contains("char_readings", tables);

        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var idxCmd = conn.CreateCommand())
        {
            idxCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='index'";
            using var r = idxCmd.ExecuteReader();
            while (r.Read())
            {
                indexes.Add(r.GetString(0));
            }
        }

        Assert.Contains("idx_entries_pinyin", indexes);
        Assert.Contains("idx_entries_initials", indexes);
        Assert.Contains("idx_entries_text", indexes);
        Assert.Contains("idx_char_pinyin", indexes);

        AssertEntry(conn, "你好", "ni hao", "nǐ hǎo", "n h", requireMeaning: true);
        AssertEntry(conn, "中国", "zhong guo", "zhōng guó", "z g", requireMeaning: true);
        AssertEntry(conn, "北京", "bei jing", "běi jīng", "b j", requireMeaning: true);
        AssertEntry(conn, "我想", "wo xiang", "wǒ xiǎng", "w x", requireMeaning: false);
        AssertEntry(conn, "绿色", "lv se", "lǜ sè", "l s", requireMeaning: true);
        AssertEntry(conn, "西安", "xi an", "xī ān", "x a", requireMeaning: true);

        AssertCharReading(conn, "我", "wo", "wǒ");
        AssertCharReading(conn, "想", "xiang", "xiǎng");
        AssertCharReading(conn, "去", "qu", "qù");
        AssertCharReading(conn, "北", "bei", "běi");
        AssertCharReading(conn, "京", "jing", "jīng");
    }

    [Fact]
    public void CompiledDictionary_EnforcesDataQualityInvariants()
    {
        var dbPath = Path.Combine(FindRepoRoot(), "data", "pinyin_dict.db");
        Assert.True(File.Exists(dbPath), $"Expected compiled dictionary at {dbPath}");

        using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        conn.Open();

        // 1. Neutral-tone particles must use neutral tone and grammatical particle meanings
        var ma = QuerySingleEntry(conn, "吗", "ma");
        Assert.Equal("ma", ma.PinyinTone);
        Assert.Contains("trợ từ", ma.MeaningVi, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gì?", ma.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var ba = QuerySingleEntry(conn, "吧", "ba");
        Assert.Equal("ba", ba.PinyinTone);
        Assert.Contains("trợ từ", ba.MeaningVi, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("quán bar", ba.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var la = QuerySingleEntry(conn, "啦", "la");
        Assert.Equal("la", la.PinyinTone);
        Assert.DoesNotContain("tượng thanh", la.MeaningVi, StringComparison.OrdinalIgnoreCase);

        // 2. Pronunciation cross-references must not leave truncated stubs, while real "phát âm" glosses are preserved
        var shui = QuerySingleEntry(conn, "谁", "shei");
        Assert.DoesNotContain("đọc là", shui.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var xue = QuerySingleEntry(conn, "血", "xue");
        Assert.DoesNotContain("đọc là", xue.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var fayin = QuerySingleEntry(conn, "发音", "fa yin");
        Assert.Contains("phát âm", fayin.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var yuyin = QuerySingleEntry(conn, "语音", "yu yin");
        Assert.Contains("phát âm", yuyin.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var duyin = QuerySingleEntry(conn, "读音", "du yin");
        Assert.Contains("cách phát âm", duyin.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var zaochen = QuerySingleEntry(conn, "早晨", "zao chen");
        Assert.DoesNotContain("cũng đọc", zaochen.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var zong = QuerySingleEntry(conn, "纵", "zong");
        Assert.DoesNotContain("cách phát âm", zong.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var zhongkan = QuerySingleEntry(conn, "中看", "zhong kan");
        Assert.DoesNotContain("cách phát âm", zhongkan.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var zi = QuerySingleEntry(conn, "姊", "zi");
        Assert.DoesNotContain("cách phát âm", zi.MeaningVi, StringComparison.OrdinalIgnoreCase);

        var linbing = QuerySingleEntry(conn, "淋病", "lin bing");
        Assert.DoesNotContain("cách phát âm", linbing.MeaningVi, StringComparison.OrdinalIgnoreCase);

        // 3. Zero 'xx' CC-CEDICT placeholder syllables in entries or char_readings
        Assert.Equal(0L, ExecuteScalarLong(
            conn,
            "SELECT COUNT(*) FROM entries WHERE pinyin_plain = 'xx' OR pinyin_plain LIKE 'xx %' OR pinyin_plain LIKE '% xx' OR pinyin_plain LIKE '% xx %'"));
        Assert.Equal(0L, ExecuteScalarLong(
            conn,
            "SELECT COUNT(*) FROM char_readings WHERE pinyin_plain = 'xx'"));

        // 4. Zero multi-char rows where non-empty hanviet has fewer tokens than char_len
        var misalignedCount = 0;
        using (var hvCmd = conn.CreateCommand())
        {
            hvCmd.CommandText = "SELECT char_len, hanviet FROM entries WHERE char_len > 1 AND hanviet != ''";
            using var reader = hvCmd.ExecuteReader();
            while (reader.Read())
            {
                var charLen = reader.GetInt32(0);
                var hanviet = reader.GetString(1);
                var tokenCount = hanviet.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                if (tokenCount < charLen)
                {
                    misalignedCount++;
                }
            }
        }

        Assert.Equal(0, misalignedCount);

        // 5. Meaning length <= 45 and freq > 0 across all rows
        Assert.Equal(0L, ExecuteScalarLong(conn, "SELECT COUNT(*) FROM entries WHERE length(meaning_vi) > 45"));
        Assert.Equal(0L, ExecuteScalarLong(conn, "SELECT COUNT(*) FROM entries WHERE freq <= 0"));
        Assert.Equal(0L, ExecuteScalarLong(conn, "SELECT COUNT(*) FROM char_readings WHERE length(meaning_vi) > 45"));
        Assert.Equal(0L, ExecuteScalarLong(conn, "SELECT COUNT(*) FROM char_readings WHERE freq <= 0"));
    }

    private static (string PinyinTone, string HanViet, string MeaningVi) QuerySingleEntry(
        SqliteConnection conn,
        string simplified,
        string pinyinPlain)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT pinyin_tone, hanviet, meaning_vi
            FROM entries
            WHERE simplified = $simp AND pinyin_plain = $py
            ORDER BY freq DESC
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$simp", simplified);
        cmd.Parameters.AddWithValue("$py", pinyinPlain);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read(), $"Missing entry '{simplified}' ({pinyinPlain})");
        return (reader.GetString(0), reader.GetString(1), reader.GetString(2));
    }

    private static long ExecuteScalarLong(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void AssertEntry(
        SqliteConnection conn,
        string simplified,
        string pinyinPlain,
        string expectedTone,
        string expectedInitials,
        bool requireMeaning)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT simplified, pinyin_tone, initials, char_len, freq, hanviet, meaning_vi
            FROM entries
            WHERE pinyin_plain = $py AND simplified = $simp
            ORDER BY freq DESC
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$py", pinyinPlain);
        cmd.Parameters.AddWithValue("$simp", simplified);

        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read(), $"Missing entry '{simplified}' ({pinyinPlain})");
        Assert.Equal(simplified, reader.GetString(0));
        Assert.Equal(expectedTone, reader.GetString(1));
        Assert.Equal(expectedInitials, reader.GetString(2));
        Assert.Equal(simplified.Length, reader.GetInt32(3));
        Assert.True(reader.GetInt32(4) > 0, $"Expected positive frequency for '{simplified}'");
        Assert.False(string.IsNullOrWhiteSpace(reader.GetString(5)), $"Missing Han-Viet for '{simplified}'");
        if (requireMeaning)
        {
            var meaning = reader.GetString(6);
            Assert.False(string.IsNullOrWhiteSpace(meaning), $"Missing Vietnamese meaning for '{simplified}'");
            Assert.True(meaning.Length <= 45, $"Meaning too long ({meaning.Length} chars) for '{simplified}': '{meaning}'");
        }
    }

    private static void AssertCharReading(
        SqliteConnection conn,
        string ch,
        string pinyinPlain,
        string expectedTone)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT pinyin_tone, hanviet, freq
            FROM char_readings
            WHERE char = $ch AND pinyin_plain = $py
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$ch", ch);
        cmd.Parameters.AddWithValue("$py", pinyinPlain);

        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read(), $"Missing char_readings entry for '{ch}' ({pinyinPlain})");
        Assert.Equal(expectedTone, reader.GetString(0));
        Assert.False(string.IsNullOrWhiteSpace(reader.GetString(1)), $"Missing Han-Viet in char_readings for '{ch}'");
        Assert.True(reader.GetInt32(2) > 0, $"Expected positive freq in char_readings for '{ch}'");
    }

    [Fact]
    public void UserSettings_Clone_CreatesIndependentDeepCopy()
    {
        var original = new UserSettings
        {
            ScriptMode = ChineseScriptMode.Traditional,
            DisplayMode = CandidateDisplayMode.Compact,
            Theme = ThemePreference.Dark,
            ChinesePunctuation = false,
            EnableLearning = false,
            ShiftToggleEnabled = false,
            StartWithWindows = true,
            ShowPinyinTone = false,
            ShowHanViet = false,
            ShowVietnameseMeaning = false,
            ShowCompactFooterGloss = false,
            FontSize = 20,
            PageSize = 7,
            ManualAnchorX = 123.5,
            ManualAnchorY = 456.25
        };

        var copy = original.Clone();

        Assert.NotSame(original, copy);
        Assert.Equal(original.ScriptMode, copy.ScriptMode);
        Assert.Equal(original.DisplayMode, copy.DisplayMode);
        Assert.Equal(original.Theme, copy.Theme);
        Assert.Equal(original.ChinesePunctuation, copy.ChinesePunctuation);
        Assert.Equal(original.EnableLearning, copy.EnableLearning);
        Assert.Equal(original.ShiftToggleEnabled, copy.ShiftToggleEnabled);
        Assert.Equal(original.StartWithWindows, copy.StartWithWindows);
        Assert.Equal(original.ShowPinyinTone, copy.ShowPinyinTone);
        Assert.Equal(original.ShowHanViet, copy.ShowHanViet);
        Assert.Equal(original.ShowVietnameseMeaning, copy.ShowVietnameseMeaning);
        Assert.Equal(original.ShowCompactFooterGloss, copy.ShowCompactFooterGloss);
        Assert.Equal(original.FontSize, copy.FontSize);
        Assert.Equal(original.PageSize, copy.PageSize);
        Assert.Equal(original.ManualAnchorX, copy.ManualAnchorX);
        Assert.Equal(original.ManualAnchorY, copy.ManualAnchorY);

        copy.FontSize = 14;
        copy.ScriptMode = ChineseScriptMode.Simplified;
        copy.ManualAnchorX = null;

        Assert.Equal(20, original.FontSize);
        Assert.Equal(ChineseScriptMode.Traditional, original.ScriptMode);
        Assert.Equal(123.5, original.ManualAnchorX);
    }

    [Theory]
    [InlineData(5, 12, 1, 5)]
    [InlineData(12, 12, 5, 5)]
    [InlineData(18, 18, 7, 7)]
    [InlineData(24, 24, 9, 9)]
    [InlineData(40, 24, 15, 9)]
    public void UserSettings_Clamp_BoundsFontSizeAndPageSize(
        int rawFontSize,
        int expectedFontSize,
        int rawPageSize,
        int expectedPageSize)
    {
        var settings = new UserSettings
        {
            FontSize = rawFontSize,
            PageSize = rawPageSize
        };

        settings.Clamp();

        Assert.Equal(expectedFontSize, settings.FontSize);
        Assert.Equal(expectedPageSize, settings.PageSize);
    }

    [Fact]
    public void InputResult_PassThrough_ReturnsUnhandledEmptyResultWithCurrentFlags()
    {
        var result = InputResult.PassThrough(
            InputLanguageMode.Chinese,
            ChineseScriptMode.Traditional,
            CandidateDisplayMode.Compact,
            cnPunct: false);

        Assert.False(result.Handled);
        Assert.Null(result.CommitText);
        Assert.False(result.ShowPopup);
        Assert.Equal(string.Empty, result.CompositionDisplay);
        Assert.Equal(string.Empty, result.PendingCommittedText);
        Assert.Empty(result.PageCandidates);
        Assert.Equal(0, result.SelectedIndexOnPage);
        Assert.Equal(0, result.CurrentPage);
        Assert.Equal(0, result.TotalPages);
        Assert.False(result.StateFlagsChanged);
        Assert.Equal(InputLanguageMode.Chinese, result.LanguageMode);
        Assert.Equal(ChineseScriptMode.Traditional, result.ScriptMode);
        Assert.Equal(CandidateDisplayMode.Compact, result.DisplayMode);
        Assert.False(result.ChinesePunctuation);
        Assert.Null(result.LearnedItems);
    }
}
