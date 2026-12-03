using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

/// <summary>
/// Read-only offline dictionary repository providing fast phrase, initial, mixed-token,
/// and single-character Pinyin/Hán-Việt lookups.
/// </summary>
public interface IDictionaryRepository : IDisposable
{
    IReadOnlyList<DictEntry> QueryByPinyin(string pinyinPlain, int limit = 50);

    IReadOnlyList<DictEntry> QueryByInitials(string initials, int charLen, int limit = 50);

    IReadOnlyList<DictEntry> QueryByMixedTokens(IReadOnlyList<SyllableToken> tokens, int limit = 40);

    IReadOnlyList<DictEntry> QueryBySimplified(string simplified, int limit = 8);

    IReadOnlyList<CharReading> GetCharReadings(string pinyinPlain, int limit = 80);

    CharReading? GetBestReadingForChar(string ch, string? preferredPinyin = null);
}
