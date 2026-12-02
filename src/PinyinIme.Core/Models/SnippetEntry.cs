namespace PinyinIme.Core.Models;

/// <summary>
/// A reusable text snippet expanded via <c>/trigger</c> commands or managed in the Snippets window.
/// </summary>
public sealed record SnippetEntry(
    string Id,
    string Trigger,
    string Title,
    string Content,
    string Category = SnippetEntry.DefaultCategory,
    int UseCount = 0,
    long UpdatedUtc = 0)
{
    public const string DefaultCategory = "Chung";
    public const int MaxTriggerLength = 32;
    public const int MaxTitleLength = 120;
    public const int MaxCategoryLength = 32;
}
