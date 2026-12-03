using PinyinIme.Core.Text;
using Xunit;

namespace PinyinIme.Tests;

public sealed class SnippetTriggerGeneratorTests
{
    [Fact]
    public void Suggest_GeneratesInitialsFromVietnameseTitle_AndDeduplicates()
    {
        Assert.Equal("bggh", SnippetTriggerGenerator.Suggest("Báo giá giao hàng", "您好"));
        Assert.Equal("ckct", SnippetTriggerGenerator.Suggest("Chữ ký cuối thư", "此致"));
        Assert.Equal("dck", SnippetTriggerGenerator.Suggest("Địa chỉ kho", "Hà Nội"));
        Assert.Equal("email", SnippetTriggerGenerator.Suggest("Email", "abc@example.com"));

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bggh", "bggh2" };
        Assert.Equal("bggh3", SnippetTriggerGenerator.Suggest("Báo giá giao hàng", "", t => taken.Contains(t)));
    }

    [Fact]
    public void Suggest_FallsBackToContent_AndStripsPlaceholders()
    {
        Assert.Equal("hht", SnippetTriggerGenerator.Suggest("", "{date_cn} Họp hàng tuần {cursor}"));
        Assert.Equal("mau", SnippetTriggerGenerator.Suggest("", "{date} {cursor}"));
    }
}
