using PinyinIme.Core.Engine;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class EndToEndCoreFlowTests : IDisposable
{
    private readonly string _tempDir;
    private readonly DictionaryRepository _dictionary;
    private readonly UserLexiconStore _userLexicon;
    private readonly ScriptConverter _scriptConverter;
    private readonly CandidateEngine _candidateEngine;

    public EndToEndCoreFlowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"PinyinIme_E2E_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var dictPath = Path.Combine(FindRepoRoot(), "data", "pinyin_dict.db");
        Assert.True(File.Exists(dictPath), $"Compiled dictionary not found at {dictPath}");

        _dictionary = new DictionaryRepository(dictPath);
        _userLexicon = new UserLexiconStore(Path.Combine(_tempDir, "user_data.db"));
        _scriptConverter = new ScriptConverter();
        _candidateEngine = new CandidateEngine(_dictionary, _userLexicon, _scriptConverter);
    }

    public void Dispose()
    {
        _userLexicon.Dispose();
        _dictionary.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void TypingNihaoSpace_CommitsNiHao_AndPopupShowsToneHanVietAndMeaning()
    {
        var session = CreateSession();

        var beforeCommit = TypeLetters(session, "nihao");
        Assert.True(beforeCommit.ShowPopup);
        Assert.NotEmpty(beforeCommit.PageCandidates);

        var top = beforeCommit.PageCandidates[0];
        Assert.Equal("你好", top.DisplayText);
        Assert.Equal("nǐ hǎo", top.PinyinTone);
        Assert.False(string.IsNullOrWhiteSpace(top.HanViet));
        Assert.False(string.IsNullOrWhiteSpace(top.MeaningVi));

        var commit = session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(commit.Handled);
        Assert.Equal("你好", commit.CommitText);
        Assert.False(commit.ShowPopup);
    }

    [Fact]
    public void TypingFullSentence_WoXiangQuBeiJing_CommitsExpectedSentence()
    {
        var session = CreateSession();

        var beforeCommit = TypeLetters(session, "woxiangqubeijing");
        Assert.True(beforeCommit.ShowPopup);
        Assert.NotEmpty(beforeCommit.PageCandidates);

        var commit = session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.True(commit.Handled);
        Assert.Equal("我想去北京", commit.CommitText);
    }

    [Fact]
    public void TypingInitials_NH_ShowsNiHaoAmongTopCandidates()
    {
        var session = CreateSession(new UserSettings { PageSize = 9 });

        var result = TypeLetters(session, "nh");
        Assert.True(result.ShowPopup);
        Assert.Contains(result.PageCandidates, c => c.DisplayText == "你好");
    }

    [Fact]
    public void TypingWithApostrophe_XiAn_RanksXiAnFirstNotXian()
    {
        var session = CreateSession();

        var result = TypeChars(session, "xi'an");
        Assert.True(result.ShowPopup);
        Assert.NotEmpty(result.PageCandidates);
        Assert.Equal("西安", result.PageCandidates[0].DisplayText);
        Assert.NotEqual("先", result.PageCandidates[0].DisplayText);
    }

    [Fact]
    public void TypingLvSe_CommitsSimplifiedAndTraditionalRespectively()
    {
        var simplifiedSession = CreateSession(new UserSettings { ScriptMode = ChineseScriptMode.Simplified });
        TypeLetters(simplifiedSession, "lvse");
        var simpCommit = simplifiedSession.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.Equal("绿色", simpCommit.CommitText);

        var traditionalSession = CreateSession(new UserSettings { ScriptMode = ChineseScriptMode.Traditional });
        TypeLetters(traditionalSession, "lvse");
        var tradCommit = traditionalSession.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.Equal("綠色", tradCommit.CommitText);
    }

    [Fact]
    public void AddingCustomWord_Pyv_CommitsImmediatelyOnType()
    {
        _userLexicon.AddCustomWord(new CustomWord(
            Id: 0,
            PinyinPlain: "pyv",
            Phrase: "拼音越",
            HanViet: "bính âm việt",
            MeaningVi: "bộ gõ Pinyin Việt",
            Priority: 100));

        var session = CreateSession();
        var beforeCommit = TypeLetters(session, "pyv");
        Assert.True(beforeCommit.ShowPopup);
        Assert.NotEmpty(beforeCommit.PageCandidates);
        Assert.Equal("拼音越", beforeCommit.PageCandidates[0].DisplayText);
        Assert.Equal("bính âm việt", beforeCommit.PageCandidates[0].HanViet);
        Assert.Equal("bộ gõ Pinyin Việt", beforeCommit.PageCandidates[0].MeaningVi);

        var commit = session.HandleKey(KeyDown(ImeKey.Space, ' '));
        Assert.Equal("拼音越", commit.CommitText);
    }

    [Fact]
    public void TypingNihaoComma_CommitsCandidateAndChineseComma()
    {
        var session = CreateSession(new UserSettings { ChinesePunctuation = true });

        TypeLetters(session, "nihao");
        var commit = session.HandleKey(KeyDown(ImeKey.Comma, ','));
        Assert.True(commit.Handled);
        Assert.Equal("你好，", commit.CommitText);
        Assert.False(commit.ShowPopup);
    }

    private InputSession CreateSession(UserSettings? settings = null)
    {
        return new InputSession(
            _candidateEngine,
            new PunctuationMapper(),
            settings ?? new UserSettings(),
            InputLanguageMode.Chinese);
    }

    private static InputResult TypeLetters(InputSession session, string letters)
        => TypeChars(session, letters);

    private static InputResult TypeChars(InputSession session, string text)
    {
        InputResult? last = null;
        foreach (var ch in text)
        {
            if (ch is >= 'a' and <= 'z')
            {
                var key = ImeKey.A + (ch - 'a');
                last = session.HandleKey(KeyDown(key, ch));
            }
            else if (ch == '\'')
            {
                last = session.HandleKey(KeyDown(ImeKey.Apostrophe, '\''));
            }
            else
            {
                throw new ArgumentException($"Unsupported test character: '{ch}'");
            }
        }

        return last ?? throw new InvalidOperationException("No keys were typed.");
    }

    private static ImeKeyEvent KeyDown(ImeKey key, char? ch = null) =>
        new(
            Key: key,
            Character: ch,
            IsKeyDown: true,
            ShiftPressed: false,
            CtrlPressed: false,
            AltPressed: false,
            WinPressed: false,
            CapsLockOn: false,
            TimestampMs: 1000);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "pinyin.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Cannot locate repo root containing pinyin.sln.");
    }
}
