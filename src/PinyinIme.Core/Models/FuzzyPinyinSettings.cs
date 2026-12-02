namespace PinyinIme.Core.Models;

public sealed class FuzzyPinyinSettings
{
    public bool Enabled { get; set; } = false;

    // Initial pairs
    public bool ZhZ { get; set; } = true;
    public bool ChC { get; set; } = true;
    public bool ShS { get; set; } = true;
    public bool NL { get; set; } = true;
    public bool FH { get; set; } = false;
    public bool RL { get; set; } = false;

    // Final pairs
    public bool AnAng { get; set; } = true;
    public bool EnEng { get; set; } = true;
    public bool InIng { get; set; } = true;
    public bool IanIang { get; set; } = false;
    public bool UanUang { get; set; } = false;

    public bool HasAnyPairEnabled =>
        Enabled && (ZhZ || ChC || ShS || NL || FH || RL || AnAng || EnEng || InIng || IanIang || UanUang);

    public FuzzyPinyinSettings Clone() => new()
    {
        Enabled = Enabled,
        ZhZ = ZhZ,
        ChC = ChC,
        ShS = ShS,
        NL = NL,
        FH = FH,
        RL = RL,
        AnAng = AnAng,
        EnEng = EnEng,
        InIng = InIng,
        IanIang = IanIang,
        UanUang = UanUang
    };
}

