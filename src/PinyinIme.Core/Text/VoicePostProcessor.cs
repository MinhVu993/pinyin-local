using System.Text.RegularExpressions;
using PinyinIme.Core.Models;

namespace PinyinIme.Core.Text;

public static partial class VoicePostProcessor
{
    [GeneratedRegex(@"\[[^\]]*\]|\((?:音乐|掌声|笑声|空白|music|applause|laughter|blank_audio)\)|（(?:音乐|掌声|笑声|空白)）", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ArtifactTagRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();

    public static string CleanAndConvert(string? rawTranscript, IScriptConverter converter, ChineseScriptMode targetMode)
    {
        if (string.IsNullOrWhiteSpace(rawTranscript))
        {
            return string.Empty;
        }

        var cleaned = ArtifactTagRegex().Replace(rawTranscript, string.Empty);
        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        return converter.ConvertFromAny(cleaned, targetMode);
    }
}
