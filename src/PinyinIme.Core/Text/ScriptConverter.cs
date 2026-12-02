using OpenccNetLib;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Text;

/// <summary>
/// Context-aware Simplified ↔ Traditional Chinese converter backed by <c>OpenccNetLib</c> (<c>s2t</c>).
/// Uses thread-safe lazy initialization so Simplified-only sessions incur zero OpenCC dictionary overhead.
/// </summary>
public sealed class ScriptConverter : IScriptConverter
{
    private static readonly Lazy<Opencc> SharedS2TConverter = new(
        static () => new Opencc(OpenccConfig.S2T, isFrozen: true),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Opencc> SharedT2SConverter = new(
        static () => new Opencc(OpenccConfig.T2S, isFrozen: true),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly object ConvertLock = new();

    /// <inheritdoc />
    public string Convert(string text, ChineseScriptMode mode)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        if (mode != ChineseScriptMode.Traditional)
        {
            return text;
        }

        var converter = SharedS2TConverter.Value;
        lock (ConvertLock)
        {
            return converter.Convert(text, punctuation: false);
        }
    }

    /// <inheritdoc />
    public string ConvertFromAny(string text, ChineseScriptMode targetMode)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var converter = targetMode == ChineseScriptMode.Traditional
            ? SharedS2TConverter.Value
            : SharedT2SConverter.Value;

        lock (ConvertLock)
        {
            return converter.Convert(text, punctuation: false);
        }
    }
}
