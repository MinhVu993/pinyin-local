using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

public interface ITypingStatsStore : IDisposable
{
    string FilePath { get; }
    bool RecoveredFromCorruption { get; }
    string? BackupFilePath { get; }

    void RecordPinyinCommit(int hanziCount, int keystrokes, bool isFirstCandidate, DateTimeOffset? now = null);
    void RecordSnippetCommit(int expandedChars, int triggerChars, DateTimeOffset? now = null);
    void RecordHandwritingCommit(int hanziCount, DateTimeOffset? now = null);
    void RecordVoiceCommit(int hanziCount, DateTimeOffset? now = null);
    TypingStatsSummary GetSummary(int chartDays = 7, DateTimeOffset? now = null);
    void ResetAll();
    void Flush();
}
