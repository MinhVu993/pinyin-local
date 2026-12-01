using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using Xunit;

namespace PinyinIme.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly List<string> _tempDirs = new();

    private string CreateTempPath(string fileName)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pinyin_storage_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return Path.Combine(dir, fileName);
    }

    private static string? TryFindCompiledDictionaryPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "pinyin.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            return null;
        }

        var path = Path.Combine(dir.FullName, "data", "pinyin_dict.db");
        return File.Exists(path) ? path : null;
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    // -------------------------------------------------------------------------
    // DictionaryRepository
    // -------------------------------------------------------------------------

    [Fact]
    public void DictionaryRepository_MissingDatabaseFile_ThrowsFileNotFoundException()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.db");
        Assert.Throws<FileNotFoundException>(() => new DictionaryRepository(missingPath));
    }

    [Fact]
    public void DictionaryRepository_QueryByPinyin_ReturnsNiHaoFirstWithMetadata()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var results = repo.QueryByPinyin("ni hao");

        Assert.Equal(3, results.Count);
        Assert.Equal("你好", results[0].Simplified);
        Assert.Equal("ni hao", results[0].PinyinPlain);
        Assert.Equal("nǐ hǎo", results[0].PinyinTone);
        Assert.Equal("n h", results[0].Initials);
        Assert.Equal(2, results[0].CharLen);
        Assert.Equal("nễ hảo", results[0].HanViet);
        Assert.Equal("xin chào", results[0].MeaningVi);
        Assert.Equal("拟好", results[1].Simplified);
        Assert.Equal("妮好", results[2].Simplified);
    }

    [Theory]
    [InlineData("  LÜ  SE ", "绿色")]
    [InlineData("lu: se", "绿色")]
    [InlineData("LV SE", "绿色")]
    public void DictionaryRepository_QueryByPinyin_NormalizesCaseSpacesAndUmlaut(string query, string expected)
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var results = repo.QueryByPinyin(query);

        Assert.NotEmpty(results);
        Assert.Equal(expected, results[0].Simplified);
    }

    [Fact]
    public void DictionaryRepository_QueryByInitials_ReturnsMatchingPhrasesOrderedByFreq()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var results = repo.QueryByInitials("n h", 2);

        Assert.NotEmpty(results);
        Assert.Equal("你好", results[0].Simplified);
        Assert.Contains(results, e => e.Simplified == "拟好");
        Assert.Contains(results, e => e.Simplified == "妮好");
    }

    [Fact]
    public void DictionaryRepository_QueryByMixedTokens_NihReturnsNiHao()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var tokens = new[]
        {
            new SyllableToken("ni", IsInitialOnly: false, StartIndex: 0, Length: 2),
            new SyllableToken("h", IsInitialOnly: true, StartIndex: 2, Length: 1)
        };

        var results = repo.QueryByMixedTokens(tokens);

        Assert.NotEmpty(results);
        Assert.Equal("你好", results[0].Simplified);
    }

    [Fact]
    public void DictionaryRepository_QueryByMixedTokens_ZhgIncludesZhongGuoAndZhengGeAndExcludesZuGuo()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var tokens = new[]
        {
            new SyllableToken("zh", IsInitialOnly: true, StartIndex: 0, Length: 2),
            new SyllableToken("g", IsInitialOnly: true, StartIndex: 2, Length: 1)
        };

        var results = repo.QueryByMixedTokens(tokens);

        Assert.Contains(results, e => e.Simplified == "中国");
        Assert.Contains(results, e => e.Simplified == "整个");
        Assert.DoesNotContain(results, e => e.Simplified == "祖国");
    }

    [Fact]
    public void DictionaryRepository_QueryByMixedTokens_TrailingPrefixZhonGMatchesOnlyZhongGuo()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var tokens = new[]
        {
            new SyllableToken("zhon", IsInitialOnly: true, StartIndex: 0, Length: 4),
            new SyllableToken("g", IsInitialOnly: true, StartIndex: 4, Length: 1)
        };

        var results = repo.QueryByMixedTokens(tokens);

        var match = Assert.Single(results);
        Assert.Equal("中国", match.Simplified);
    }

    [Fact]
    public void DictionaryRepository_QueryByMixedTokens_SingleDoubleInitialZhExcludesZu()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var tokens = new[]
        {
            new SyllableToken("zh", IsInitialOnly: true, StartIndex: 0, Length: 2)
        };

        var results = repo.QueryByMixedTokens(tokens);

        Assert.Contains(results, e => e.Simplified == "中");
        Assert.Contains(results, e => e.Simplified == "整");
        Assert.DoesNotContain(results, e => e.Simplified == "祖");
    }

    [Fact]
    public void DictionaryRepository_DifferentLimits_DoNotCollideInLruCache()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var limited = repo.QueryByPinyin("ni hao", limit: 1);
        var full = repo.QueryByPinyin("ni hao", limit: 10);

        Assert.Single(limited);
        Assert.Equal("你好", limited[0].Simplified);
        Assert.Equal(3, full.Count);
    }

    [Fact]
    public void DictionaryRepository_QueryByMixedTokens_AllFullOrAllSingleInitial_DelegatesCleanly()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var fullTokens = new[]
        {
            new SyllableToken("ni", IsInitialOnly: false, StartIndex: 0, Length: 2),
            new SyllableToken("hao", IsInitialOnly: false, StartIndex: 2, Length: 3)
        };
        var initialTokens = new[]
        {
            new SyllableToken("n", IsInitialOnly: true, StartIndex: 0, Length: 1),
            new SyllableToken("h", IsInitialOnly: true, StartIndex: 1, Length: 1)
        };

        var fullResults = repo.QueryByMixedTokens(fullTokens);
        var initResults = repo.QueryByMixedTokens(initialTokens);

        Assert.Equal("你好", fullResults[0].Simplified);
        Assert.Equal("你好", initResults[0].Simplified);
    }

    [Fact]
    public void DictionaryRepository_GetCharReadingsAndBestReadingForChar_UseRamPreload()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath);

        var readings = repo.GetCharReadings("ni", limit: 4);
        Assert.Equal(4, readings.Count);
        Assert.Equal("你", readings[0].Char);
        Assert.Equal("泥", readings[1].Char);
        Assert.Equal("拟", readings[2].Char);
        Assert.Equal("妮", readings[3].Char);

        var niBest = repo.GetBestReadingForChar("你", "ni");
        Assert.NotNull(niBest);
        Assert.Equal("nǐ", niBest.PinyinTone);
        Assert.Equal("nễ", niBest.HanViet);

        // Polyphone char: preferred reading wins over higher-frequency default
        var changDefault = repo.GetBestReadingForChar("长");
        Assert.NotNull(changDefault);
        Assert.Equal("chang", changDefault.PinyinPlain);
        Assert.Equal("cháng", changDefault.PinyinTone);

        var changPreferred = repo.GetBestReadingForChar("长", "ZHANG");
        Assert.NotNull(changPreferred);
        Assert.Equal("zhang", changPreferred.PinyinPlain);
        Assert.Equal("zhǎng", changPreferred.PinyinTone);

        // Unknown preferred pinyin falls back to highest-freq reading
        var changFallback = repo.GetBestReadingForChar("长", "unknown");
        Assert.NotNull(changFallback);
        Assert.Equal("chang", changFallback.PinyinPlain);

        Assert.Null(repo.GetBestReadingForChar("不存在"));
    }

    [Fact]
    public void DictionaryRepository_LruCache_ReturnsCachedResultsAndEvictsLeastRecentlyUsed()
    {
        using var fixture = new TestDictionaryFixture();
        using var repo = new DictionaryRepository(fixture.DbPath, cacheCapacity: 2);

        // Populate cache to capacity 2: [bei jing (MRU), ni hao (LRU)]
        var firstNiHao = repo.QueryByPinyin("ni hao");
        var firstBeiJing = repo.QueryByPinyin("bei jing");
        Assert.Equal("xin chào", firstNiHao[0].MeaningVi);
        Assert.Equal("Bắc Kinh", firstBeiJing[0].MeaningVi);

        // Mutate the underlying temp DB out-of-band so we can observe cache hits vs DB re-reads
        var writerConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = fixture.DbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();
        using (var writer = new SqliteConnection(writerConnStr))
        {
            writer.Open();
            using var cmd = writer.CreateCommand();
            cmd.CommandText = """
                UPDATE entries SET meaning_vi = 'MODIFIED_NIHAO' WHERE simplified = '你好';
                UPDATE entries SET meaning_vi = 'MODIFIED_BEIJING' WHERE simplified = '北京';
                """;
            cmd.ExecuteNonQuery();
        }

        // Cache hit on "ni hao" returns cached snapshot AND promotes "ni hao" to MRU
        // Cache order is now: [ni hao (MRU), bei jing (LRU)]
        var cachedNiHao = repo.QueryByPinyin("ni hao");
        Assert.Equal("xin chào", cachedNiHao[0].MeaningVi);
        Assert.Same(firstNiHao, cachedNiHao);

        // Querying a 3rd key evicts LRU ("bei jing"), keeping "ni hao" cached
        // Cache order is now: [zhong guo (MRU), ni hao (LRU)]
        var zhongGuo = repo.QueryByPinyin("zhong guo");
        Assert.Equal("中国", zhongGuo[0].Simplified);

        // "ni hao" is STILL cached (proving LRU promotion worked)
        var stillCachedNiHao = repo.QueryByPinyin("ni hao");
        Assert.Equal("xin chào", stillCachedNiHao[0].MeaningVi);

        // "bei jing" was evicted, so querying it re-reads the updated DB row
        var reloadedBeiJing = repo.QueryByPinyin("bei jing");
        Assert.Equal("MODIFIED_BEIJING", reloadedBeiJing[0].MeaningVi);
    }

    [Fact]
    public void DictionaryRepository_ConcurrentQueries_AreThreadSafe()
    {
        using var fixture = new TestDictionaryFixture();
        using IDictionaryRepository repo = new DictionaryRepository(fixture.DbPath, cacheCapacity: 16);

        var mixedTokens = new[]
        {
            new SyllableToken("zh", IsInitialOnly: true, StartIndex: 0, Length: 2),
            new SyllableToken("g", IsInitialOnly: true, StartIndex: 2, Length: 1)
        };

        Parallel.For(0, 200, i =>
        {
            switch (i % 5)
            {
                case 0:
                    var p = repo.QueryByPinyin("ni hao");
                    Assert.Equal("你好", p[0].Simplified);
                    break;
                case 1:
                    var init = repo.QueryByInitials("n h", 2);
                    Assert.Equal("你好", init[0].Simplified);
                    break;
                case 2:
                    var mixed = repo.QueryByMixedTokens(mixedTokens);
                    Assert.Contains(mixed, e => e.Simplified == "中国");
                    Assert.DoesNotContain(mixed, e => e.Simplified == "祖国");
                    break;
                case 3:
                    var chars = repo.GetCharReadings("ni");
                    Assert.Equal("你", chars[0].Char);
                    break;
                default:
                    var best = repo.GetBestReadingForChar("长", "zhang");
                    Assert.Equal("zhǎng", best?.PinyinTone);
                    break;
            }
        });
    }

    [Fact]
    public void DictionaryRepository_CompiledDictionary_QueriesExpectedEntriesFast()
    {
        var compiledPath = TryFindCompiledDictionaryPath();
        if (compiledPath is null)
        {
            return;
        }

        using IDictionaryRepository repo = new DictionaryRepository(compiledPath);

        var niHao = repo.QueryByPinyin("ni hao");
        Assert.NotEmpty(niHao);
        Assert.Equal("你好", niHao[0].Simplified);
        Assert.Equal("nǐ hǎo", niHao[0].PinyinTone);

        var nhInitials = repo.QueryByInitials("n h", 2);
        Assert.Contains(nhInitials, e => e.Simplified == "你好");

        var zhgTokens = new[]
        {
            new SyllableToken("zh", IsInitialOnly: true, StartIndex: 0, Length: 2),
            new SyllableToken("g", IsInitialOnly: true, StartIndex: 2, Length: 1)
        };
        var zhg = repo.QueryByMixedTokens(zhgTokens);
        Assert.Contains(zhg, e => e.Simplified == "中国");
        Assert.DoesNotContain(zhg, e => e.Simplified == "祖国");

        // Verify hot lookup latency is well under 5ms
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            _ = repo.QueryByPinyin("ni hao");
            _ = repo.GetCharReadings("ni");
        }
        sw.Stop();
        Assert.True(sw.Elapsed.TotalMilliseconds / 100.0 < 5.0, $"Expected < 5ms per hot lookup, got {sw.Elapsed.TotalMilliseconds / 100.0:F3}ms");
    }

    [Fact]
    public void DictionaryRepository_CompiledDictionary_UncachedColdLookupsStayFast()
    {
        var compiledPath = TryFindCompiledDictionaryPath();
        if (compiledPath is null)
        {
            return;
        }

        using IDictionaryRepository repo = new DictionaryRepository(compiledPath);

        // Warm up SQLite page cache once, then measure strictly distinct uncached queries
        _ = repo.QueryByPinyin("a");

        var coldPinyinQueries = new[]
        {
            "wo men", "zhong guo", "bei jing", "shang hai", "xue xi",
            "dian nao", "peng you", "gong zuo", "shi jian", "wen ti"
        };

        var coldMixedQueries = new SyllableToken[][]
        {
            [new("sh", true, 0, 2), new("h", true, 2, 1)],
            [new("ch", true, 0, 2), new("f", true, 2, 1)],
            [new("zh", true, 0, 2), new("w", true, 2, 1)],
            [new("ni", false, 0, 2), new("h", true, 2, 1)],
            [new("zhon", true, 0, 4), new("g", true, 4, 1)]
        };

        var sw = Stopwatch.StartNew();
        foreach (var q in coldPinyinQueries)
        {
            var results = repo.QueryByPinyin(q);
            Assert.NotEmpty(results);
        }

        foreach (var tokens in coldMixedQueries)
        {
            var results = repo.QueryByMixedTokens(tokens);
            Assert.NotEmpty(results);
        }
        sw.Stop();

        var totalQueries = coldPinyinQueries.Length + coldMixedQueries.Length;
        var avgMs = sw.Elapsed.TotalMilliseconds / totalQueries;
        Assert.True(avgMs < 5.0, $"Expected < 5ms average cold lookup across {totalQueries} distinct queries, got {avgMs:F3}ms");
    }

    [Fact]
    public void DictionaryRepository_ArgumentValidationAndDisposeContract_BehaveCorrectly()
    {
        using var fixture = new TestDictionaryFixture();

        Assert.Throws<ArgumentOutOfRangeException>(() => new DictionaryRepository(fixture.DbPath, cacheCapacity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DictionaryRepository(fixture.DbPath, cacheCapacity: -10));

        var repo = new DictionaryRepository(fixture.DbPath);
        Assert.Throws<ArgumentNullException>(() => repo.QueryByMixedTokens(null!));

        // Double Dispose must be idempotent
        repo.Dispose();
        repo.Dispose();

        Assert.Throws<ObjectDisposedException>(() => repo.QueryByPinyin("ni hao"));
        Assert.Throws<ObjectDisposedException>(() => repo.QueryByInitials("n h", 2));
        Assert.Throws<ObjectDisposedException>(() => repo.QueryByMixedTokens(new[] { new SyllableToken("ni", false, 0, 2) }));
        Assert.Throws<ObjectDisposedException>(() => repo.GetCharReadings("ni"));
        Assert.Throws<ObjectDisposedException>(() => repo.GetBestReadingForChar("你"));
    }

    // -------------------------------------------------------------------------
    // UserLexiconStore
    // -------------------------------------------------------------------------

    [Fact]
    public void UserLexiconStore_CreatesMissingParentDirectoryAndHealthyFlag()
    {
        var rootDir = Path.Combine(Path.GetTempPath(), $"pinyin_nested_{Guid.NewGuid():N}");
        _tempDirs.Add(rootDir);
        var nestedPath = Path.Combine(rootDir, "sub1", "sub2", "user_data.db");

        using IUserLexiconStore store = new UserLexiconStore(nestedPath);

        Assert.True(File.Exists(nestedPath));
        Assert.False(store.RecoveredFromCorruption);
        Assert.Null(store.BackupFilePath);
    }

    [Fact]
    public void UserLexiconStore_RecordUsageAndClearHistory_TracksCountsWithoutTouchingCustomWords()
    {
        var dbPath = CreateTempPath("user_data.db");
        using IUserLexiconStore store = new UserLexiconStore(dbPath);

        store.AddCustomWord(new CustomWord(0, "pyv", "拼音越", "phiên âm việt", "bộ gõ Pinyin Việt", 200));

        store.RecordUsage("拟好", "NI  HAO", utcSeconds: 1_700_000_000);
        var firstMap = store.GetFrequenciesByPinyin("ni hao");
        Assert.True(firstMap.TryGetValue("拟好", out var firstEntry));
        Assert.Equal(1, firstEntry.UseCount);
        Assert.Equal(1_700_000_000, firstEntry.LastUsedUtc);

        store.RecordUsage("拟好", "ni hao", utcSeconds: 1_700_000_500);
        var secondMap = store.GetFrequenciesByPinyin("ni hao");
        Assert.True(secondMap.TryGetValue("拟好", out var secondEntry));
        Assert.Equal(2, secondEntry.UseCount);
        Assert.Equal(1_700_000_500, secondEntry.LastUsedUtc);

        store.ClearHistory();

        Assert.Empty(store.GetFrequenciesByPinyin("ni hao"));
        var remainingCustomWords = store.GetAllCustomWords();
        Assert.Single(remainingCustomWords);
        Assert.Equal("拼音越", remainingCustomWords[0].Phrase);
    }

    [Fact]
    public void UserLexiconStore_CustomWordCrudAndSearch_WorksEndToEnd()
    {
        var dbPath = CreateTempPath("user_crud.db");
        using IUserLexiconStore store = new UserLexiconStore(dbPath);

        var id1 = store.AddCustomWord(new CustomWord(0, "LÜ  SE", "绿色测试", "lục sắc", "màu xanh đặc biệt", 100));
        var id2 = store.AddCustomWord(new CustomWord(0, "lv se", "绿茶", "lục trà", "Trà Xanh", 250));
        var id3 = store.AddCustomWord(new CustomWord(0, "pyv", "拼音越", "phiên âm việt", "Ứng dụng tiếng Việt", 150));

        Assert.True(id1 > 0);
        Assert.True(id2 > id1);
        Assert.True(id3 > id2);

        // Query by pinyin orders by priority DESC
        var byPinyin = store.GetCustomWordsByPinyin("lu: se");
        Assert.Equal(2, byPinyin.Count);
        Assert.Equal("绿茶", byPinyin[0].Phrase);
        Assert.Equal("lv se", byPinyin[0].PinyinPlain);
        Assert.Equal("绿色测试", byPinyin[1].Phrase);

        // GetAll orders by priority DESC, id DESC
        var all = store.GetAllCustomWords();
        Assert.Equal(new[] { "绿茶", "拼音越", "绿色测试" }, all.Select(w => w.Phrase).ToArray());

        // Case-insensitive search across pinyin, phrase, hanviet, meaning_vi (including Vietnamese diacritics)
        Assert.Single(store.GetAllCustomWords("trà xanh"));
        Assert.Single(store.GetAllCustomWords("PHIÊN ÂM"));
        Assert.Single(store.GetAllCustomWords("拼音越"));
        Assert.Equal(2, store.GetAllCustomWords("lv se").Count);
        Assert.Single(store.GetAllCustomWords("ĐẶC BIỆT"));

        // Update
        store.UpdateCustomWord(new CustomWord(id1, "lv se", "绿色升级", "lục sắc thăng cấp", "xanh lá mới", 500));
        var updatedByPinyin = store.GetCustomWordsByPinyin("lv se");
        Assert.Equal("绿色升级", updatedByPinyin[0].Phrase);
        Assert.Equal(500, updatedByPinyin[0].Priority);
        Assert.Equal("xanh lá mới", updatedByPinyin[0].MeaningVi);

        // Delete
        store.DeleteCustomWord(id2);
        Assert.Single(store.GetCustomWordsByPinyin("lv se"));
        Assert.Equal(2, store.GetAllCustomWords().Count);
    }

    [Fact]
    public void UserLexiconStore_CsvRoundTrip_PreservesCommasQuotesNewlinesAndSkipsInvalidRows()
    {
        var sourcePath = CreateTempPath("csv_source.db");
        var targetPath = CreateTempPath("csv_target.db");

        string exportedCsv;
        using (IUserLexiconStore source = new UserLexiconStore(sourcePath))
        {
            source.AddCustomWord(new CustomWord(
                0,
                "ni hao",
                "你好呀",
                "nễ hảo nha",
                "xin chào, \"bạn thân\" nhé",
                300));
            source.AddCustomWord(new CustomWord(
                0,
                "lv se",
                "绿洲",
                "lục châu",
                "ốc đảo\nxanh mát",
                120));

            exportedCsv = source.ExportCustomWordsCsv();
        }

        Assert.StartsWith("pinyin,phrase,hanviet,meaning_vi,priority", exportedCsv, StringComparison.Ordinal);

        using (IUserLexiconStore target = new UserLexiconStore(targetPath))
        {
            // Include UTF-8 BOM, blank lines, and invalid lines alongside valid exported CSV
            var augmentedCsv = "\uFEFF" + exportedCsv
                + "\r\n\r\n"
                + ",missing_pinyin,hv,mv,100\r\n"
                + "missing_phrase,,hv,mv,100\r\n";

            var importedCount = target.ImportCustomWordsCsv(augmentedCsv);
            Assert.Equal(2, importedCount);

            var words = target.GetAllCustomWords();
            Assert.Equal(2, words.Count);

            var first = words[0];
            Assert.Equal("ni hao", first.PinyinPlain);
            Assert.Equal("你好呀", first.Phrase);
            Assert.Equal("nễ hảo nha", first.HanViet);
            Assert.Equal("xin chào, \"bạn thân\" nhé", first.MeaningVi);
            Assert.Equal(300, first.Priority);

            var second = words[1];
            Assert.Equal("lv se", second.PinyinPlain);
            Assert.Equal("绿洲", second.Phrase);
            Assert.Equal("lục châu", second.HanViet);
            Assert.Equal("ốc đảo\nxanh mát", second.MeaningVi);
            Assert.Equal(120, second.Priority);

            // Re-importing the same CSV must not create duplicate (pinyin_plain, phrase) rows
            target.ImportCustomWordsCsv(exportedCsv);
            Assert.Equal(2, target.GetAllCustomWords().Count);
        }
    }

    [Fact]
    public void UserLexiconStore_CorruptDatabaseFile_BacksUpAndRecoversCleanly()
    {
        var dbPath = CreateTempPath("corrupt_user.db");
        var corruptPayload = Encoding.UTF8.GetBytes("NOT A SQLITE DB");
        File.WriteAllBytes(dbPath, corruptPayload);
        File.WriteAllBytes(dbPath + "-wal", Encoding.UTF8.GetBytes("STALE WAL"));
        File.WriteAllBytes(dbPath + "-shm", Encoding.UTF8.GetBytes("STALE SHM"));
        File.WriteAllBytes(dbPath + "-journal", Encoding.UTF8.GetBytes("STALE JOURNAL"));

        using IUserLexiconStore store = new UserLexiconStore(dbPath);

        Assert.True(store.RecoveredFromCorruption);
        Assert.NotNull(store.BackupFilePath);
        Assert.Contains(".bak.", store.BackupFilePath, StringComparison.Ordinal);
        Assert.True(File.Exists(store.BackupFilePath));
        Assert.Equal(corruptPayload, File.ReadAllBytes(store.BackupFilePath));
        Assert.True(File.Exists(store.BackupFilePath + "-wal"));
        Assert.True(File.Exists(store.BackupFilePath + "-shm"));
        Assert.True(File.Exists(store.BackupFilePath + "-journal"));
        Assert.False(File.Exists(dbPath + "-journal"));

        // Recovered database must be fully usable
        var id = store.AddCustomWord(new CustomWord(0, "ni hao", "你好世界", "nễ hảo thế giới", "xin chào thế giới", 150));
        Assert.True(id > 0);
        Assert.Single(store.GetCustomWordsByPinyin("ni hao"));

        store.RecordUsage("你好", "ni hao", utcSeconds: 1_700_001_000);
        var freqs = store.GetFrequenciesByPinyin("ni hao");
        Assert.Equal(1, freqs["你好"].UseCount);
    }

    [Fact]
    public void UserLexiconStore_CorruptSqliteBodyWithValidHeader_RecoversViaQuickCheck()
    {
        var dbPath = CreateTempPath("corrupt_body.db");

        // Create a valid non-WAL SQLite database with multiple pages, then corrupt its interior B-tree page
        using (var store = new UserLexiconStore(dbPath))
        {
            for (var i = 0; i < 120; i++)
            {
                store.AddCustomWord(new CustomWord(0, $"ci{i}", $"词{i}", $"từ {i}", $"nghĩa kiểm thử dài hơn số {i}", 100 + i));
            }
        }

        var bytes = File.ReadAllBytes(dbPath);
        Assert.True(bytes.Length > 4096, $"Expected multi-page SQLite DB, got {bytes.Length} bytes.");
        // Keep the 100-byte SQLite header intact and corrupt page 2 (offset 4096+)
        for (var i = 4096; i < Math.Min(bytes.Length, 4096 + 512); i++)
        {
            bytes[i] = 0xFF;
        }
        File.WriteAllBytes(dbPath, bytes);

        using IUserLexiconStore recovered = new UserLexiconStore(dbPath);

        Assert.True(recovered.RecoveredFromCorruption);
        Assert.NotNull(recovered.BackupFilePath);
        Assert.True(File.Exists(recovered.BackupFilePath));

        var id = recovered.AddCustomWord(new CustomWord(0, "ce shi", "测试", "trắc thí", "kiểm thử", 100));
        Assert.True(id > 0);
        Assert.Single(recovered.GetCustomWordsByPinyin("ce shi"));
    }

    [Fact]
    public void UserLexiconStore_ConcurrentReadWrite_IsThreadSafe()
    {
        var dbPath = CreateTempPath("concurrent_user.db");
        using IUserLexiconStore store = new UserLexiconStore(dbPath);

        store.AddCustomWord(new CustomWord(0, "ni hao", "你好啊", "nễ hảo a", "chào nhé", 200));

        Parallel.For(0, 40, i =>
        {
            store.RecordUsage("你好", "ni hao", utcSeconds: 1_700_000_000 + i);
            _ = store.GetFrequenciesByPinyin("ni hao");
            _ = store.GetCustomWordsByPinyin("ni hao");
        });

        var freqs = store.GetFrequenciesByPinyin("ni hao");
        Assert.Equal(40, freqs["你好"].UseCount);
    }

    [Fact]
    public void UserLexiconStore_ReopenAfterDispose_PreservesUserFreqAndCustomWordsAcrossWal()
    {
        var dbPath = CreateTempPath("durable_wal.db");
        long addedId;

        using (IUserLexiconStore first = new UserLexiconStore(dbPath))
        {
            addedId = first.AddCustomWord(new CustomWord(0, "pyv", "拼音越", "phiên âm việt", "bộ gõ", 320));
            first.AddCustomWord(new CustomWord(0, "ni hao", "你好呀", "nễ hảo nha", "chào bạn", 150));
            first.RecordUsage("拟好", "ni hao", utcSeconds: 1_700_010_000);
            first.RecordUsage("拟好", "ni hao", utcSeconds: 1_700_010_050);
            first.RecordUsage("中国", "zhong guo", utcSeconds: 1_700_010_100);
        }

        using IUserLexiconStore reopened = new UserLexiconStore(dbPath);
        Assert.False(reopened.RecoveredFromCorruption);
        Assert.Null(reopened.BackupFilePath);

        var niHaoFreq = reopened.GetFrequenciesByPinyin("ni hao");
        Assert.Equal(2, niHaoFreq["拟好"].UseCount);
        Assert.Equal(1_700_010_050, niHaoFreq["拟好"].LastUsedUtc);

        var zgFreq = reopened.GetFrequenciesByPinyin("zhong guo");
        Assert.Equal(1, zgFreq["中国"].UseCount);

        var allWords = reopened.GetAllCustomWords();
        Assert.Equal(2, allWords.Count);
        Assert.Equal(addedId, allWords[0].Id);
        Assert.Equal("拼音越", allWords[0].Phrase);
        Assert.Equal(320, allWords[0].Priority);
        Assert.Single(reopened.GetCustomWordsByPinyin("pyv"));
    }

    [Fact]
    public void UserLexiconStore_ImportCsv_HandlesHeaderlessTwoColumnAndInvalidPriorityFallback()
    {
        var dbPath = CreateTempPath("csv_headerless.db");
        using IUserLexiconStore store = new UserLexiconStore(dbPath);

        var csv = """
            ni hao,你好呀
            lv se,绿茶,lục trà,trà xanh,NOT_A_NUMBER
            lv se,绿茶,lục trà mới,trà xanh thượng hạng,275
            """;

        var imported = store.ImportCustomWordsCsv(csv);
        Assert.Equal(3, imported);

        var all = store.GetAllCustomWords();
        Assert.Equal(2, all.Count);

        // Updated upsert row (priority 275) appears first
        Assert.Equal("绿茶", all[0].Phrase);
        Assert.Equal("lục trà mới", all[0].HanViet);
        Assert.Equal("trà xanh thượng hạng", all[0].MeaningVi);
        Assert.Equal(275, all[0].Priority);

        // Headerless 2-column row defaults hanviet/meaning to empty and priority to 100
        Assert.Equal("你好呀", all[1].Phrase);
        Assert.Equal(string.Empty, all[1].HanViet);
        Assert.Equal(string.Empty, all[1].MeaningVi);
        Assert.Equal(100, all[1].Priority);

        // Explicit invalid priority fallback without subsequent overwrite
        var fallbackCount = store.ImportCustomWordsCsv("ce shi,测试,trắc thí,thử nghiệm,invalid_int");
        Assert.Equal(1, fallbackCount);
        var ceShi = Assert.Single(store.GetCustomWordsByPinyin("ce shi"));
        Assert.Equal(100, ceShi.Priority);
    }

    [Fact]
    public void UserLexiconStore_NonCorruptionSqliteError_DoesNotQuarantineHealthyDatabase()
    {
        var dbPath = CreateTempPath("readonly_healthy.db");
        var dir = Path.GetDirectoryName(dbPath)!;

        // Create a healthy valid SQLite database with partial schema so UserLexiconStore's
        // CREATE TABLE IF NOT EXISTS custom_words must perform a write and hits SQLITE_READONLY (8)
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
        using (var conn = new SqliteConnection(connStr))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE user_freq (
                    phrase        TEXT    NOT NULL,
                    pinyin_plain  TEXT    NOT NULL,
                    use_count     INTEGER NOT NULL DEFAULT 1,
                    last_used_utc INTEGER NOT NULL,
                    PRIMARY KEY (phrase, pinyin_plain)
                );
                INSERT INTO user_freq (phrase, pinyin_plain, use_count, last_used_utc)
                VALUES ('你好', 'ni hao', 7, 1700020000);
                """;
            cmd.ExecuteNonQuery();
        }

        // Mark DB file read-only so SQLite fails with SQLITE_READONLY (8), which is NOT corruption
        File.SetAttributes(dbPath, FileAttributes.ReadOnly);
        try
        {
            var ex = Assert.Throws<SqliteException>(() => new UserLexiconStore(dbPath));
            Assert.Equal(8, ex.SqliteErrorCode); // SQLITE_READONLY

            // Healthy DB must NOT be moved/quarantined to a .bak.* file
            Assert.Empty(Directory.GetFiles(dir, "*.bak.*"));
            Assert.True(File.Exists(dbPath));
        }
        finally
        {
            File.SetAttributes(dbPath, FileAttributes.Normal);
        }

        // Once writable again, original data is completely intact and custom_words schema completes cleanly
        using IUserLexiconStore reopened = new UserLexiconStore(dbPath);
        Assert.False(reopened.RecoveredFromCorruption);
        Assert.Null(reopened.BackupFilePath);
        Assert.Equal(7, reopened.GetFrequenciesByPinyin("ni hao")["你好"].UseCount);
    }

    [Fact]
    public void UserLexiconStore_ArgumentValidationAndDisposeContract_BehaveCorrectly()
    {
        Assert.Throws<ArgumentException>(() => new UserLexiconStore("   "));

        var dbPath = CreateTempPath("validation_dispose.db");
        var store = new UserLexiconStore(dbPath);

        Assert.Throws<ArgumentNullException>(() => store.AddCustomWord(null!));
        Assert.Throws<ArgumentException>(() => store.AddCustomWord(new CustomWord(0, "   ", "你好", "", "")));
        Assert.Throws<ArgumentException>(() => store.AddCustomWord(new CustomWord(0, "ni hao", "   ", "", "")));

        Assert.Throws<ArgumentNullException>(() => store.UpdateCustomWord(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.UpdateCustomWord(new CustomWord(0, "ni hao", "你好", "", "")));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.UpdateCustomWord(new CustomWord(-5, "ni hao", "你好", "", "")));
        Assert.Throws<ArgumentException>(() => store.UpdateCustomWord(new CustomWord(1, "   ", "你好", "", "")));
        Assert.Throws<ArgumentException>(() => store.UpdateCustomWord(new CustomWord(1, "ni hao", "   ", "", "")));

        // Double Dispose must be idempotent
        store.Dispose();
        store.Dispose();

        Assert.Throws<ObjectDisposedException>(() => store.GetFrequenciesByPinyin("ni hao"));
        Assert.Throws<ObjectDisposedException>(() => store.RecordUsage("你好", "ni hao"));
        Assert.Throws<ObjectDisposedException>(() => store.ClearHistory());
        Assert.Throws<ObjectDisposedException>(() => store.GetCustomWordsByPinyin("ni hao"));
        Assert.Throws<ObjectDisposedException>(() => store.GetAllCustomWords());
        Assert.Throws<ObjectDisposedException>(() => store.AddCustomWord(new CustomWord(0, "ni", "你", "", "")));
        Assert.Throws<ObjectDisposedException>(() => store.UpdateCustomWord(new CustomWord(1, "ni", "你", "", "")));
        Assert.Throws<ObjectDisposedException>(() => store.DeleteCustomWord(1));
        Assert.Throws<ObjectDisposedException>(() => store.ImportCustomWordsCsv("ni,你"));
        Assert.Throws<ObjectDisposedException>(() => store.ExportCustomWordsCsv());
    }
}
