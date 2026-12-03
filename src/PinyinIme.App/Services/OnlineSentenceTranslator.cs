using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PinyinIme.App.Services;

/// <summary>
/// Lightweight online full-sentence translator with an in-memory cache and 3-tier provider fallback
/// (Google clients5 -> Google gtx -> MyMemory). Never throws on network, rate-limit, or parse errors.
/// </summary>
public sealed class OnlineSentenceTranslator
{
    private const int MaxCacheEntries = 512;

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly ConcurrentDictionary<string, string> _cache = new(StringComparer.Ordinal);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(4)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        return client;
    }

    public async Task<string?> TranslateAsync(
        string text,
        string targetLang = "vi",
        string sourceLang = "auto",
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalizedText = text.Trim();
        var normalizedTarget = string.IsNullOrWhiteSpace(targetLang) ? "vi" : targetLang.Trim();
        var normalizedSource = string.IsNullOrWhiteSpace(sourceLang) ? "auto" : sourceLang.Trim();
        var cacheKey = $"{normalizedSource}|{normalizedTarget}|{normalizedText}";

        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var translated =
            await TryGoogleClients5Async(normalizedText, normalizedSource, normalizedTarget, ct).ConfigureAwait(false)
            ?? await TryGoogleGtxAsync(normalizedText, normalizedSource, normalizedTarget, ct).ConfigureAwait(false)
            ?? await TryMyMemoryAsync(normalizedText, normalizedSource, normalizedTarget, ct).ConfigureAwait(false);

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

    private static async Task<string?> TryGoogleClients5Async(string text, string sourceLang, string targetLang, CancellationToken ct)
    {
        try
        {
            var url = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl={Uri.EscapeDataString(sourceLang)}&tl={Uri.EscapeDataString(targetLang)}&q={Uri.EscapeDataString(text)}";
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

            // Format: [["translated text", "detectedLang"]] or ["translated text"]
            var first = root[0];
            if (first.ValueKind == JsonValueKind.String)
            {
                var s = first.GetString()?.Trim();
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }

            if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0 && first[0].ValueKind == JsonValueKind.String)
            {
                var s = first[0].GetString()?.Trim();
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> TryGoogleGtxAsync(string text, string sourceLang, string targetLang, CancellationToken ct)
    {
        try
        {
            var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sourceLang)}&tl={Uri.EscapeDataString(targetLang)}&dt=t&q={Uri.EscapeDataString(text)}";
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
            return string.IsNullOrWhiteSpace(translated) ? null : translated;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> TryMyMemoryAsync(string text, string sourceLang, string targetLang, CancellationToken ct)
    {
        try
        {
            var mmSource = sourceLang.Equals("auto", StringComparison.OrdinalIgnoreCase)
                ? (targetLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "vi" : "zh")
                : sourceLang;
            var url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={Uri.EscapeDataString(mmSource)}|{Uri.EscapeDataString(targetLang)}";
            using var response = await SharedHttpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("responseData", out var data)
                && data.TryGetProperty("translatedText", out var textProp)
                && textProp.ValueKind == JsonValueKind.String)
            {
                var translated = textProp.GetString()?.Trim();
                return string.IsNullOrWhiteSpace(translated) ? null : translated;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }
}
