namespace PinyinIme.App.Services;

/// <summary>
/// Offline-only stub for sentence translation.
/// All external HTTP/API calls are disabled so the application runs 100% offline.
/// Callers automatically fall back to local dictionary lookup (<c>pinyin_dict.db</c>).
/// </summary>
public sealed class OnlineSentenceTranslator
{
    public Task<string?> TranslateAsync(
        string text,
        string targetLang = "vi",
        string sourceLang = "auto",
        CancellationToken ct = default)
    {
        return Task.FromResult<string?>(null);
    }
}
