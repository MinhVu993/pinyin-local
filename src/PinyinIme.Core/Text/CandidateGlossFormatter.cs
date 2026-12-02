using PinyinIme.Core.Models;

namespace PinyinIme.Core.Text;

public static class CandidateGlossFormatter
{
    private const string Separator = " · ";

    public static string FormatGloss(Candidate candidate, UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(settings);

        var parts = new List<string>(3);

        if (settings.ShowPinyinTone && !string.IsNullOrWhiteSpace(candidate.PinyinTone))
        {
            parts.Add(candidate.PinyinTone.Trim());
        }

        if (settings.ShowHanViet && !string.IsNullOrWhiteSpace(candidate.HanViet))
        {
            parts.Add(candidate.HanViet.Trim());
        }

        if (settings.ShowVietnameseMeaning && !string.IsNullOrWhiteSpace(candidate.MeaningVi))
        {
            parts.Add(candidate.MeaningVi.Trim());
        }

        return parts.Count == 0 ? string.Empty : string.Join(Separator, parts);
    }

    public static string FormatSuffixGloss(Candidate candidate, UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(settings);

        var parts = new List<string>(2);

        if (settings.ShowHanViet && !string.IsNullOrWhiteSpace(candidate.HanViet))
        {
            parts.Add(candidate.HanViet.Trim());
        }

        if (settings.ShowVietnameseMeaning && !string.IsNullOrWhiteSpace(candidate.MeaningVi))
        {
            parts.Add(candidate.MeaningVi.Trim());
        }

        return parts.Count == 0 ? string.Empty : string.Join(Separator, parts);
    }
}
