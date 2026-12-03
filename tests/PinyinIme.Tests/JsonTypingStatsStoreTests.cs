using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using Xunit;

namespace PinyinIme.Tests;

public sealed class JsonTypingStatsStoreTests : IDisposable
{
    private readonly string _tempDir;

    public JsonTypingStatsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_stats_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private string TempFile(string name = "typing_stats.json") => Path.Combine(_tempDir, name);

    [Fact]
    public void CountHanziChars_HandlesHanziPunctuationMixedAndExtB()
    {
        Assert.Equal(0, JsonTypingStatsStore.CountHanziChars(null));
        Assert.Equal(0, JsonTypingStatsStore.CountHanziChars(""));
        Assert.Equal(0, JsonTypingStatsStore.CountHanziChars("Hello, Tiếng Việt! 123，。！？"));
        Assert.Equal(4, JsonTypingStatsStore.CountHanziChars("你好世界！"));
        Assert.Equal(2, JsonTypingStatsStore.CountHanziChars("Xin chào 中国 2026"));
        // CJK Extension B character U+20000 (𠀀) is a surrogate pair in UTF-16
        Assert.Equal(3, JsonTypingStatsStore.CountHanziChars("中\U00020000文"));
    }

    [Fact]
    public void RecordPinyinCommit_TracksHanziFirstCandidateRateAndCpm()
    {
        var path = TempFile();
        var t0 = new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);

        using var store = new JsonTypingStatsStore(path);
        // First commit (burst estimate: clamp(2 * 0.45, 0.5, 4.0) = 0.9s)
        store.RecordPinyinCommit(hanziCount: 2, keystrokes: 5, isFirstCandidate: true, now: t0);
        // Second commit 3.1s later (within 10s window -> +3.1s, total active = 4.0s)
        store.RecordPinyinCommit(hanziCount: 4, keystrokes: 8, isFirstCandidate: true, now: t0.AddSeconds(3.1));
        // Third commit 30s later (pause > 10s -> burst estimate: clamp(4 * 0.45, 0.5, 4.0) = 1.8s, total = 5.8s)
        store.RecordPinyinCommit(hanziCount: 4, keystrokes: 9, isFirstCandidate: false, now: t0.AddSeconds(33.1));

        var summary = store.GetSummary(chartDays: 7, now: t0.AddMinutes(1));
        Assert.Equal(10, summary.TodayHanzi);
        Assert.Equal(10, summary.TotalHanzi);
        Assert.Equal(3, summary.TotalCommits);
        Assert.Equal(66.7, summary.FirstCandidateRatePercent);
        // 10 hanzi / (5.8 / 60) = 103.448 -> 103 CPM
        Assert.Equal(103, summary.AverageCpm);
    }

    [Fact]
    public void RecordSnippetHandwritingAndVoice_AggregatesCorrectly()
    {
        var path = TempFile();
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

        using var store = new JsonTypingStatsStore(path);
        store.RecordSnippetCommit(expandedChars: 25, triggerChars: 5, now: now);
        store.RecordSnippetCommit(expandedChars: 3, triggerChars: 6, now: now.AddSeconds(2)); // saved clamped to 0
        store.RecordHandwritingCommit(hanziCount: 2, now: now.AddSeconds(4));
        store.RecordVoiceCommit(hanziCount: 6, now: now.AddSeconds(8));

        var summary = store.GetSummary(chartDays: 7, now: now);
        Assert.Equal(2, summary.TotalSnippets);
        Assert.Equal(20, summary.TotalSnippetCharsSaved);
        Assert.Equal(1, summary.TotalHandwriting);
        Assert.Equal(1, summary.TotalVoice);
        Assert.Equal(8, summary.TodayHanzi);
        Assert.Equal(8, summary.TotalHanzi);
    }

    [Fact]
    public void Streaks_ComputesCurrentAndBestAcrossTodayYesterdayAndGaps()
    {
        var path = TempFile();
        var day1 = new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);

        using var store = new JsonTypingStatsStore(path);
        // 4-day streak: June 1..4
        store.RecordPinyinCommit(2, 4, true, day1);
        store.RecordPinyinCommit(2, 4, true, day1.AddDays(1));
        store.RecordPinyinCommit(2, 4, true, day1.AddDays(2));
        store.RecordPinyinCommit(2, 4, true, day1.AddDays(3));

        // Gap on June 5, then 2-day streak: June 6..7
        store.RecordPinyinCommit(2, 4, true, day1.AddDays(5));
        store.RecordPinyinCommit(2, 4, true, day1.AddDays(6));

        // On June 7 (today active): current = 2, best = 4
        var onJune7 = store.GetSummary(7, day1.AddDays(6));
        Assert.Equal(2, onJune7.CurrentStreakDays);
        Assert.Equal(4, onJune7.BestStreakDays);

        // On June 8 (yesterday active, today 0): current = 2, best = 4
        var onJune8 = store.GetSummary(7, day1.AddDays(7));
        Assert.Equal(2, onJune8.CurrentStreakDays);
        Assert.Equal(4, onJune8.BestStreakDays);

        // On June 9 (broken streak): current = 0, best = 4
        var onJune9 = store.GetSummary(7, day1.AddDays(8));
        Assert.Equal(0, onJune9.CurrentStreakDays);
        Assert.Equal(4, onJune9.BestStreakDays);
    }

    [Fact]
    public void GetSummary_ReturnsContinuousDateSeriesFillingMissingDaysWithZero()
    {
        var path = TempFile();
        var today = new DateTimeOffset(2026, 6, 20, 10, 0, 0, TimeSpan.Zero);

        using var store = new JsonTypingStatsStore(path);
        store.RecordPinyinCommit(5, 10, true, today.AddDays(-2));
        store.RecordPinyinCommit(3, 6, true, today);

        var summary7 = store.GetSummary(chartDays: 7, now: today);
        Assert.Equal(7, summary7.DailySeries.Count);
        Assert.Equal("2026-06-14", summary7.DailySeries[0].Date);
        Assert.Equal("2026-06-20", summary7.DailySeries[6].Date);
        Assert.Equal(0, summary7.DailySeries[0].HanziCount);
        Assert.Equal(5, summary7.DailySeries[4].HanziCount);
        Assert.Equal(0, summary7.DailySeries[5].HanziCount);
        Assert.Equal(3, summary7.DailySeries[6].HanziCount);

        var summary30 = store.GetSummary(chartDays: 30, now: today);
        Assert.Equal(30, summary30.DailySeries.Count);
        Assert.Equal("2026-05-22", summary30.DailySeries[0].Date);
        Assert.Equal("2026-06-20", summary30.DailySeries[29].Date);
        Assert.Equal(8, summary30.Last7DaysHanzi);
        Assert.Equal(8, summary30.Last30DaysHanzi);
    }

    [Fact]
    public void Persistence_ReloadsData_ResetAllClears_AndRecoversFromCorruption()
    {
        var path = TempFile();
        var now = new DateTimeOffset(2026, 6, 20, 10, 0, 0, TimeSpan.Zero);

        using (var store = new JsonTypingStatsStore(path))
        {
            store.RecordPinyinCommit(12, 24, true, now);
            store.RecordSnippetCommit(20, 4, now);
        }

        using (var reloaded = new JsonTypingStatsStore(path))
        {
            Assert.False(reloaded.RecoveredFromCorruption);
            var summary = reloaded.GetSummary(7, now);
            Assert.Equal(12, summary.TotalHanzi);
            Assert.Equal(1, summary.TotalSnippets);
            Assert.Equal(16, summary.TotalSnippetCharsSaved);

            reloaded.ResetAll();
            var afterReset = reloaded.GetSummary(7, now);
            Assert.Equal(0, afterReset.TotalHanzi);
            Assert.Equal(0, afterReset.TotalSnippets);
        }

        // Write corrupt JSON and verify recovery + backup
        File.WriteAllText(path, "{ not valid json !!!");
        using var recovered = new JsonTypingStatsStore(path);
        Assert.True(recovered.RecoveredFromCorruption);
        Assert.NotNull(recovered.BackupFilePath);
        Assert.True(File.Exists(recovered.BackupFilePath));
        Assert.Equal(0, recovered.GetSummary(7, now).TotalHanzi);
    }

    [Fact]
    public void UserLexiconStore_GetTopLearnedPhrases_RanksByUseCountThenLastUsedThenPhrase()
    {
        var dbPath = TempFile("user_lexicon.db");
        using var store = new UserLexiconStore(dbPath);

        // "你好" used 3 times
        store.RecordUsage("你好", "nihao", utcSeconds: 100);
        store.RecordUsage("你好", "nihao", utcSeconds: 200);
        store.RecordUsage("你好", "nihao", utcSeconds: 300);

        // "谢谢" used 2 times, more recent
        store.RecordUsage("谢谢", "xiexie", utcSeconds: 500);
        store.RecordUsage("谢谢", "xiexie", utcSeconds: 600);

        // "中国" used 2 times, older
        store.RecordUsage("中国", "zhongguo", utcSeconds: 100);
        store.RecordUsage("中国", "zhongguo", utcSeconds: 200);

        // Tie on UseCount=1 and LastUsedUtc=400 -> Phrase ASC
        store.RecordUsage("北京", "beijing", utcSeconds: 400);
        store.RecordUsage("上海", "shanghai", utcSeconds: 400);

        var top = store.GetTopLearnedPhrases(limit: 10);
        Assert.Equal(5, top.Count);
        Assert.Equal("你好", top[0].Phrase);
        Assert.Equal(3, top[0].UseCount);
        Assert.Equal("谢谢", top[1].Phrase);
        Assert.Equal(2, top[1].UseCount);
        Assert.Equal("中国", top[2].Phrase);
        Assert.Equal(2, top[2].UseCount);
        Assert.Equal("上海", top[3].Phrase);
        Assert.Equal("北京", top[4].Phrase);

        var top2 = store.GetTopLearnedPhrases(limit: 2);
        Assert.Equal(2, top2.Count);
        Assert.Equal("你好", top2[0].Phrase);
        Assert.Equal("谢谢", top2[1].Phrase);
    }

    [Fact]
    public void UserSettings_EnableTypingStats_DefaultsTrueAndClones()
    {
        var settings = new UserSettings();
        Assert.True(settings.EnableTypingStats);

        settings.EnableTypingStats = false;
        var clone = settings.Clone();
        Assert.False(clone.EnableTypingStats);
    }
}
