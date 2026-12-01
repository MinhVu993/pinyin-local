namespace PinyinIme.Core.Models;

public sealed record Candidate(
    string SimplifiedText,
    string DisplayText,
    string PinyinPlain,
    string PinyinTone,
    string HanViet,
    string MeaningVi,
    int ConsumedSyllables,
    double Score,
    MatchKind Kind);

public sealed record CustomWord(
    long Id,
    string PinyinPlain,
    string Phrase,
    string HanViet,
    string MeaningVi,
    int Priority = 100);

public sealed record UserFreqEntry(
    string Phrase,
    string PinyinPlain,
    int UseCount,
    long LastUsedUtc);

public sealed record DictEntry(
    string Simplified,
    string PinyinPlain,
    string PinyinTone,
    string Initials,
    int CharLen,
    int Freq,
    string HanViet,
    string MeaningVi);

public sealed record CharReading(
    string Char,
    string PinyinPlain,
    string PinyinTone,
    string HanViet,
    string MeaningVi,
    int Freq);

public sealed record SyllableToken(
    string Text,
    bool IsInitialOnly,
    int StartIndex,
    int Length);

public sealed record SegmentationPath(
    IReadOnlyList<SyllableToken> Tokens,
    int FullSyllableCount);
