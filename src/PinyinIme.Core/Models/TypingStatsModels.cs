namespace PinyinIme.Core.Models;

public sealed record DailyTypingStat(
    string Date,
    int HanziCount = 0,
    int KeystrokeCount = 0,
    int CommitCount = 0,
    int FirstCandidateHits = 0,
    int SnippetCount = 0,
    int SnippetCharsSaved = 0,
    int HandwritingCount = 0,
    int VoiceCount = 0,
    double ActiveSeconds = 0.0);

public sealed record TypingStatsSummary(
    int TodayHanzi,
    int Last7DaysHanzi,
    int Last30DaysHanzi,
    long TotalHanzi,
    int AverageCpm,
    int CurrentStreakDays,
    int BestStreakDays,
    double FirstCandidateRatePercent,
    int TotalCommits,
    int TotalSnippets,
    long TotalSnippetCharsSaved,
    int TotalHandwriting,
    int TotalVoice,
    IReadOnlyList<DailyTypingStat> DailySeries);
