using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

/// <summary>
/// Read-write store for user frequency learning (<c>user_freq</c>) and personal custom words
/// (<c>custom_words</c>) with automatic corrupt-database backup and recovery.
/// </summary>
public interface IUserLexiconStore : IDisposable
{
    bool RecoveredFromCorruption { get; }

    string? BackupFilePath { get; }

    IReadOnlyDictionary<string, UserFreqEntry> GetFrequenciesByPinyin(string pinyinPlain);

    IReadOnlyList<UserFreqEntry> GetTopLearnedPhrases(int limit = 10);

    void RecordUsage(string phrase, string pinyinPlain, long? utcSeconds = null);

    void ClearHistory();

    IReadOnlyList<CustomWord> GetCustomWordsByPinyin(string pinyinPlain);

    IReadOnlyList<CustomWord> GetAllCustomWords(string? search = null);

    long AddCustomWord(CustomWord word);

    void UpdateCustomWord(CustomWord word);

    void DeleteCustomWord(long id);

    int ImportCustomWordsCsv(string csvContent);

    string ExportCustomWordsCsv();
}
