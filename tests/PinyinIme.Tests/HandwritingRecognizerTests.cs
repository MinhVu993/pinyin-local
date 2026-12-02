using PinyinIme.Core.Handwriting;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class HandwritingRecognizerTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "pinyin.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Cannot locate repo root");
    }

    [Fact]
    public void HandwritingRecognizer_LoadsCompiledDatabaseAndRecognizesBasicHanzi()
    {
        var root = FindRepoRoot();
        var hwPath = Path.Combine(root, "data", "handwriting_strokes.bin");
        var dictPath = Path.Combine(root, "data", "pinyin_dict.db");
        Assert.True(File.Exists(hwPath), $"Missing {hwPath}");

        var recognizer = new HandwritingRecognizer(hwPath);
        Assert.True(recognizer.CharacterCount > 9000, $"Expected >9000 characters, got {recognizer.CharacterCount}");

        using var dict = new DictionaryRepository(dictPath);
        var converter = new ScriptConverter();

        // Draw "一" (single horizontal stroke left -> right)
        var yiStrokes = new List<IReadOnlyList<StrokePoint>>
        {
            new[] { new StrokePoint(20, 120), new StrokePoint(220, 118) }
        };
        var yiMatches = recognizer.Recognize(yiStrokes, dict, converter, ChineseScriptMode.Simplified, maxResults: 8);
        Assert.NotEmpty(yiMatches);
        Assert.Equal("一", yiMatches[0].DisplayChar);
        Assert.Equal("yī", yiMatches[0].PinyinTone);

        // Draw "十" (horizontal stroke then vertical stroke)
        var shiStrokes = new List<IReadOnlyList<StrokePoint>>
        {
            new[] { new StrokePoint(20, 110), new StrokePoint(220, 108) },
            new[] { new StrokePoint(120, 20), new StrokePoint(120, 230) }
        };
        var shiMatches = recognizer.Recognize(shiStrokes, dict, converter, ChineseScriptMode.Simplified, maxResults: 8);
        Assert.Contains(shiMatches.Take(3), m => m.DisplayChar == "十");

        // Draw "三" (3 horizontal strokes top -> bottom)
        var sanStrokes = new List<IReadOnlyList<StrokePoint>>
        {
            new[] { new StrokePoint(50, 40), new StrokePoint(200, 40) },
            new[] { new StrokePoint(65, 120), new StrokePoint(185, 120) },
            new[] { new StrokePoint(20, 200), new StrokePoint(230, 200) }
        };
        var sanMatches = recognizer.Recognize(sanStrokes, dict, converter, ChineseScriptMode.Simplified, maxResults: 8);
        Assert.Contains(sanMatches.Take(3), m => m.DisplayChar == "三");

        // Draw "人" (left-falling stroke + right-falling stroke)
        var renStrokes = new List<IReadOnlyList<StrokePoint>>
        {
            new[] { new StrokePoint(130, 20), new StrokePoint(90, 130), new StrokePoint(30, 220) },
            new[] { new StrokePoint(110, 95), new StrokePoint(165, 165), new StrokePoint(230, 220) }
        };
        var renMatches = recognizer.Recognize(renStrokes, dict, converter, ChineseScriptMode.Simplified, maxResults: 8);
        Assert.Contains(renMatches.Take(5), m => m.DisplayChar == "人");
    }
}

