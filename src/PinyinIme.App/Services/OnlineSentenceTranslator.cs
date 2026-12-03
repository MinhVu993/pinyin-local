using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PinyinIme.App.Services;

/// <summary>
/// Lightweight online full-sentence translator with an in-memory cache and strict timeout.
/// Never throws on network, timeout, or parse failures so callers can cleanly keep offline fallback text.
/// </summary>
public sealed class OnlineSentenceTranslator
{
    private const int MaxCacheEntries = 512;

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMilliseconds(2500)
    };

    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.Ordinal);

    public async Task<string?> TranslateAsync(string text, string targetLang = "vi", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalizedText = text.Trim();
        var normalizedLang = string.IsNullOrWhiteSpace(targetLang) ? "vi" : targetLang.Trim();
        var cacheKey = $"{normalizedLang}|{normalizedText}";

        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        try
        {
            var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={Uri.EscapeDataString(normalizedLang)}&dt=t&q={Uri.EscapeDataString(normalizedText)}";
            using var response = await SharedHttpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            {
                return null;
            }

            var chunks = root[0];
            if (chunks.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var sb = new StringBuilder();
            foreach (var chunk in chunks.EnumerateArray())
            {
                if (chunk.ValueKind == JsonValueKind.Array && chunk.GetArrayLength() > 0 && chunk[0].ValueKind == JsonValueKind.String)
                {
                    var piece = chunk[0].GetString();
                    if (!string.IsNullOrEmpty(piece))
                    {
                        sb.Append(piece);
                    }
                }
            }

            var translated = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(translated))
            {
                return null;
            }

            if (_cache.Count >= MaxCacheEntries)
            {
                _cache.Clear();
            }

            _cache[cacheKey] = translated;
            return translated;
        }
        catch
        {
            return null;
        }
    }
}
