using PinyinIme.Core.Models;
using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class VoicePostProcessorTests
{
    [Fact]
    public void CleanAndConvert_StripsWhisperArtifactsAndNormalizesScript()
    {
        var converter = new ScriptConverter();

        // Whisper sometimes outputs Traditional or blank-audio tags
        Assert.Equal(string.Empty, VoicePostProcessor.CleanAndConvert("[BLANK_AUDIO]", converter, ChineseScriptMode.Simplified));
        Assert.Equal(string.Empty, VoicePostProcessor.CleanAndConvert("  (音乐)  ", converter, ChineseScriptMode.Simplified));

        // Traditional -> Simplified normalization when Simplified mode is active
        var simp = VoicePostProcessor.CleanAndConvert("  你好，我想去北京學習漢語。 [音乐] ", converter, ChineseScriptMode.Simplified);
        Assert.Equal("你好，我想去北京学习汉语。", simp);

        // Simplified -> Traditional normalization when Traditional mode is active
        var trad = VoicePostProcessor.CleanAndConvert("你好，我想去北京学习汉语。", converter, ChineseScriptMode.Traditional);
        Assert.Equal("你好，我想去北京學習漢語。", trad);
    }

    [Fact]
    public void UserSettings_VoiceFields_CloneAndClampSafely()
    {
        var settings = new UserSettings
        {
            VoiceModel = (VoiceModelSize)99,
            VoiceAutoCommit = false
        };

        settings.Clamp();
        Assert.Equal(VoiceModelSize.Base, settings.VoiceModel);
        Assert.False(settings.VoiceAutoCommit);

        settings.VoiceModel = VoiceModelSize.Small;
        var clone = settings.Clone();
        Assert.Equal(VoiceModelSize.Small, clone.VoiceModel);
        Assert.False(clone.VoiceAutoCommit);
    }
}
