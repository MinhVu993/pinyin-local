using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using Xunit;

namespace PinyinIme.Tests;

public sealed class JsonSnippetStoreTests : IDisposable
{
    private readonly List<string> _tempDirs = new();

    private string CreateTempPath(string fileName = "snippets.json")
    {
        var dir = Path.Combine(Path.GetTempPath(), $"pinyin_snippet_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return Path.Combine(dir, fileName);
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    // -------------------------------------------------------------------------
    // Constructor & NormalizeTrigger
    // -------------------------------------------------------------------------

    [Fact]
    public void DefaultFilePath_PointsInsideAppDataPinyinImeSnippetsJson()
    {
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PinyinIme",
            "snippets.json");

        Assert.Equal(expected, JsonSnippetStore.DefaultFilePath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_NullOrWhitespacePath_ThrowsArgumentException(string? path)
    {
        Assert.ThrowsAny<ArgumentException>(() => new JsonSnippetStore(path!));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("///", "")]
    [InlineData("  /Hi ", "hi")]
    [InlineData("///Meet_2026-V1!@#", "meet_2026-v1")]
    [InlineData("XinChào中文123", "xincho123")]
    [InlineData("/a b c", "abc")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_extra", "abcdefghijklmnopqrstuvwxyz012345")]
    public void NormalizeTrigger_TrimsStripsLeadingSlashesLowercasesAsciiAndCapsAt32(string? raw, string expected)
    {
        Assert.Equal(expected, JsonSnippetStore.NormalizeTrigger(raw));
    }

    // -------------------------------------------------------------------------
    // First-run seeding & JSON format
    // -------------------------------------------------------------------------

    [Fact]
    public void FirstRun_MissingFile_SeedsSixStarterSnippetsAndWritesHumanReadableUtf8NoBomJson()
    {
        var nestedDir = Path.Combine(Path.GetTempPath(), $"pinyin_snippet_nested_{Guid.NewGuid():N}", "sub", "dir");
        _tempDirs.Add(Directory.GetParent(Directory.GetParent(nestedDir)!.FullName)!.FullName);
        var path = Path.Combine(nestedDir, "snippets.json");

        ISnippetStore store = new JsonSnippetStore(path);

        Assert.Equal(path, store.FilePath);
        Assert.False(store.RecoveredFromCorruption);
        Assert.Null(store.BackupFilePath);
        Assert.True(File.Exists(path));

        var all = store.GetAll();
        Assert.Equal(6, all.Count);

        var hexGuidRegex = new Regex("^[0-9a-f]{32}$");
        foreach (var item in all)
        {
            Assert.Matches(hexGuidRegex, item.Id);
            Assert.Equal(0, item.UseCount);
            Assert.True(item.UpdatedUtc > 0);
        }

        AssertStarter(store, "hi", "Giao tiếp", "Lời chào lịch sự", "您好，请问有什么可以帮您？");
        AssertStarter(store, "thx", "Giao tiếp", "Cảm ơn đối tác", "非常感谢您的支持与配合！");
        AssertStarter(store, "reply", "Công việc", "Xác nhận đã nhận", "收到，谢谢！我核对后会尽快回复您。");
        AssertStarter(store, "sig", "Công việc", "Chữ ký cuối thư", "此致\n敬礼！\n{date_cn}");
        AssertStarter(store, "meet", "Công việc", "Mẫu lịch họp", "会议时间：{date_cn} {time}\n会议主题：{cursor}");
        AssertStarter(store, "quote", "Kinh doanh", "Hỏi báo giá & giao hàng", "您好，请问这款产品目前的报价和交期是多少？{cursor}");

        // Verify UTF-8 without BOM and unescaped Hanzi/Vietnamese text in JSON envelope
        var rawBytes = File.ReadAllBytes(path);
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);

        var rawJson = Encoding.UTF8.GetString(rawBytes);
        Assert.Contains("您好，请问有什么可以帮您？", rawJson, StringComparison.Ordinal);
        Assert.Contains("Lời chào lịch sự", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"version\": 1", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"seeded\": true", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"items\":", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"useCount\":", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"updatedUtc\":", rawJson, StringComparison.Ordinal);
    }

    [Fact]
    public void SeededEmptyFile_NeverReSeedsAfterUserDeletesAllItems()
    {
        var path = CreateTempPath();
        var store = new JsonSnippetStore(path);
        foreach (var item in store.GetAll().ToArray())
        {
            Assert.True(store.Delete(item.Id));
        }

        Assert.Empty(store.GetAll());

        // Reload from disk: must NOT re-seed
        var reloaded = new JsonSnippetStore(path);
        Assert.False(reloaded.RecoveredFromCorruption);
        Assert.Empty(reloaded.GetAll());
    }

    [Fact]
    public void ExplicitSeededTrueWithEmptyItems_NeverReSeeds()
    {
        var path = CreateTempPath();
        File.WriteAllText(path, """{ "version": 1, "seeded": true, "items": [] }""", new UTF8Encoding(false));

        var store = new JsonSnippetStore(path);

        Assert.False(store.RecoveredFromCorruption);
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void ExplicitSeededFalseWithEmptyItems_SeedsStarterSnippets()
    {
        var path = CreateTempPath();
        File.WriteAllText(path, """{ "version": 1, "seeded": false, "items": [] }""", new UTF8Encoding(false));

        var store = new JsonSnippetStore(path);

        Assert.False(store.RecoveredFromCorruption);
        Assert.Equal(6, store.GetAll().Count);
    }

    // -------------------------------------------------------------------------
    // Corruption recovery
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("{ broken json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("12345")]
    [InlineData("{}")]
    [InlineData("""{ "version": 1, "seeded": "yes", "items": [] }""")]
    [InlineData("""{ "version": 1, "seeded": true, "items": "not-an-array" }""")]
    public void CorruptFile_BacksUpOriginalCreatesCleanSeededStoreAndSetsFlags(string corruptText)
    {
        var path = CreateTempPath();
        var corruptBytes = Encoding.UTF8.GetBytes(corruptText);
        File.WriteAllBytes(path, corruptBytes);

        var store = new JsonSnippetStore(path);

        Assert.True(store.RecoveredFromCorruption);
        Assert.NotNull(store.BackupFilePath);
        Assert.Contains(".bak.", store.BackupFilePath, StringComparison.Ordinal);
        Assert.True(File.Exists(store.BackupFilePath));
        Assert.Equal(corruptBytes, File.ReadAllBytes(store.BackupFilePath));
        Assert.Equal(6, store.GetAll().Count);

        // Reloading recovered store succeeds cleanly without corruption flag
        var reloaded = new JsonSnippetStore(path);
        Assert.False(reloaded.RecoveredFromCorruption);
        Assert.Equal(6, reloaded.GetAll().Count);
    }

    [Fact]
    public void CorruptFile_RepeatedRecoveriesCreateUniqueBackupFiles()
    {
        var path = CreateTempPath();
        File.WriteAllText(path, "{ first corrupt");
        var first = new JsonSnippetStore(path);

        File.WriteAllText(path, "{ second corrupt");
        var second = new JsonSnippetStore(path);

        Assert.NotNull(first.BackupFilePath);
        Assert.NotNull(second.BackupFilePath);
        Assert.NotEqual(first.BackupFilePath, second.BackupFilePath);
        Assert.Equal("{ first corrupt", File.ReadAllText(first.BackupFilePath!));
        Assert.Equal("{ second corrupt", File.ReadAllText(second.BackupFilePath!));
    }

    // -------------------------------------------------------------------------
    // Upsert, Delete, RecordUse, Lookup
    // -------------------------------------------------------------------------

    [Fact]
    public void Upsert_NewEntry_NormalizesFieldsGeneratesGuidAndPersists()
    {
        var path = CreateTempPath();
        var store = new JsonSnippetStore(path);

        var longTitle = new string('T', 150);
        var longCategory = new string('C', 50);

        var saved = store.Upsert(new SnippetEntry(
            Id: "",
            Trigger: "  /Bank-Info_01! ",
            Title: "  " + longTitle + "  ",
            Content: "Line1\r\nLine2\rLine3",
            Category: "   ",
            UseCount: 0,
            UpdatedUtc: 0));

        Assert.Matches("^[0-9a-f]{32}$", saved.Id);
        Assert.Equal("bank-info_01", saved.Trigger);
        Assert.Equal(120, saved.Title.Length);
        Assert.Equal("Line1\nLine2\nLine3", saved.Content);
        Assert.Equal("Chung", saved.Category);
        Assert.Equal(0, saved.UseCount);
        Assert.True(saved.UpdatedUtc > 0);

        var withLongCat = store.Upsert(new SnippetEntry(
            Id: "",
            Trigger: "cattest",
            Title: "Category cap test",
            Content: "Content",
            Category: longCategory));
        Assert.Equal(32, withLongCat.Category.Length);

        // Surrogate pair straddling MaxTitleLength (120) or MaxCategoryLength (32) must not be split
        var surrogateTitle = new string('a', 119) + "😀tail";
        var surrogateCategory = new string('c', 31) + "😀tail";
        var surrogateSaved = store.Upsert(new SnippetEntry(
            Id: "",
            Trigger: "surrtest",
            Title: surrogateTitle,
            Content: "Content",
            Category: surrogateCategory));
        Assert.Equal(119, surrogateSaved.Title.Length);
        Assert.False(char.IsHighSurrogate(surrogateSaved.Title[^1]));
        Assert.Equal(31, surrogateSaved.Category.Length);
        Assert.False(char.IsHighSurrogate(surrogateSaved.Category[^1]));

        // Verify persistence and lookup helpers
        var reloaded = new JsonSnippetStore(path);
        Assert.Equal(saved, reloaded.GetById(saved.Id));
        Assert.Equal(saved, reloaded.GetByTrigger("/BANK-INFO_01"));
        Assert.Null(reloaded.GetById("does-not-exist"));
        Assert.Null(reloaded.GetByTrigger("///"));
    }

    [Fact]
    public void Upsert_InvalidInputs_ThrowsArgumentException()
    {
        var store = new JsonSnippetStore(CreateTempPath());

        Assert.Throws<ArgumentNullException>(() => store.Upsert(null!));
        Assert.Throws<ArgumentException>(() => store.Upsert(new SnippetEntry("", "///", "Title", "Body")));
        Assert.Throws<ArgumentException>(() => store.Upsert(new SnippetEntry("", "valid", "   ", "Body")));
        Assert.Throws<ArgumentException>(() => store.Upsert(new SnippetEntry("", "valid", "Title", "   ")));
    }

    [Fact]
    public void Upsert_ExistingId_UpdatesInPlaceAndRejectsTriggerCollisionWithDifferentItem()
    {
        var path = CreateTempPath();
        var store = new JsonSnippetStore(path);

        var hi = store.GetByTrigger("hi")!;
        store.RecordUse(hi.Id, utcSeconds: 1_700_000_100);
        hi = store.GetById(hi.Id)!;
        Assert.Equal(1, hi.UseCount);

        // Renaming trigger to an unused value succeeds and preserves Id & UseCount
        var updated = store.Upsert(new SnippetEntry(
            Id: hi.Id,
            Trigger: "/hello",
            Title: "Updated greeting",
            Content: "你好世界",
            Category: "Giao tiếp",
            UseCount: 0,
            UpdatedUtc: 1_700_000_200));

        Assert.Equal(hi.Id, updated.Id);
        Assert.Equal("hello", updated.Trigger);
        Assert.Equal(1, updated.UseCount);
        Assert.Equal(1_700_000_200, updated.UpdatedUtc);
        Assert.Null(store.GetByTrigger("hi"));
        Assert.Equal(updated, store.GetByTrigger("hello"));

        // Colliding with another item's trigger ('thx') MUST throw InvalidOperationException
        Assert.Throws<InvalidOperationException>(() => store.Upsert(new SnippetEntry(
            Id: hi.Id,
            Trigger: "/THX",
            Title: "Should fail",
            Content: "Nope")));

        // Store state remains intact after rejected collision
        Assert.Equal("hello", store.GetById(hi.Id)!.Trigger);
        Assert.Equal("Cảm ơn đối tác", store.GetByTrigger("thx")!.Title);
    }

    [Fact]
    public void Upsert_ExistingIdWithStaleLowerUseCount_PreservesHigherStoredUseCount()
    {
        var store = new JsonSnippetStore(CreateTempPath());
        var hi = store.GetByTrigger("hi")!;

        for (var i = 0; i < 5; i++)
        {
            store.RecordUse(hi.Id, utcSeconds: 1_700_000_000 + i);
        }

        // Simulate stale UI edit snapshot with older UseCount = 2
        var updated = store.Upsert(new SnippetEntry(
            Id: hi.Id,
            Trigger: hi.Trigger,
            Title: "Edited title",
            Content: hi.Content,
            Category: hi.Category,
            UseCount: 2,
            UpdatedUtc: 1_700_000_500));

        Assert.Equal(5, updated.UseCount);
        Assert.Equal(5, store.GetById(hi.Id)!.UseCount);
    }

    [Fact]
    public void RecordUse_AtIntMaxValue_SaturatesWithoutOverflow()
    {
        var path = CreateTempPath();
        File.WriteAllText(path, """{ "version": 1, "seeded": true, "items": [] }""", new UTF8Encoding(false));
        var store = new JsonSnippetStore(path);

        var saved = store.Upsert(new SnippetEntry("", "maxuse", "Max", "Body", UseCount: int.MaxValue));
        store.RecordUse(saved.Id, utcSeconds: 1_700_000_999);

        var after = store.GetById(saved.Id)!;
        Assert.Equal(int.MaxValue, after.UseCount);
        Assert.Equal(1_700_000_999, after.UpdatedUtc);
    }

    [Fact]
    public void Upsert_EmptyOrUnknownIdWithMatchingTrigger_UpdatesExistingPreservingIdAndUseCount()
    {
        var store = new JsonSnippetStore(CreateTempPath());
        var existing = store.GetByTrigger("hi")!;
        store.RecordUse(existing.Id, utcSeconds: 1_700_000_010);
        store.RecordUse(existing.Id, utcSeconds: 1_700_000_020);

        var mergedByEmptyId = store.Upsert(new SnippetEntry(
            Id: "",
            Trigger: "/HI",
            Title: "Merged title",
            Content: "Merged content",
            Category: "Cá nhân",
            UseCount: 999,
            UpdatedUtc: 1_700_000_500));

        Assert.Equal(existing.Id, mergedByEmptyId.Id);
        Assert.Equal(2, mergedByEmptyId.UseCount);
        Assert.Equal("Merged title", mergedByEmptyId.Title);
        Assert.Equal("Merged content", mergedByEmptyId.Content);
        Assert.Equal("Cá nhân", mergedByEmptyId.Category);
        Assert.Equal(1_700_000_500, mergedByEmptyId.UpdatedUtc);
        Assert.Equal(6, store.GetAll().Count);

        var mergedByUnknownId = store.Upsert(new SnippetEntry(
            Id: "00000000000000000000000000000000",
            Trigger: "hi",
            Title: "Merged again",
            Content: "Updated body"));

        Assert.Equal(existing.Id, mergedByUnknownId.Id);
        Assert.Equal(2, mergedByUnknownId.UseCount);
        Assert.Equal("Merged again", mergedByUnknownId.Title);
    }

    [Fact]
    public void Delete_RemovesExistingItemAndReturnsFalseForMissing()
    {
        var path = CreateTempPath();
        var store = new JsonSnippetStore(path);
        var target = store.GetByTrigger("quote")!;

        Assert.True(store.Delete(target.Id));
        Assert.False(store.Delete(target.Id));
        Assert.False(store.Delete(""));
        Assert.Null(store.GetById(target.Id));
        Assert.Equal(5, store.GetAll().Count);

        var reloaded = new JsonSnippetStore(path);
        Assert.Equal(5, reloaded.GetAll().Count);
        Assert.Null(reloaded.GetByTrigger("quote"));
    }

    // -------------------------------------------------------------------------
    // Sorting, GetAll, GetCategories, SearchForCommand
    // -------------------------------------------------------------------------

    [Fact]
    public void SnapshotOrdering_SortsByUseCountDescThenUpdatedUtcDescThenTriggerAsc()
    {
        var path = CreateTempPath();
        File.WriteAllText(path, """{ "version": 1, "seeded": true, "items": [] }""", new UTF8Encoding(false));
        var store = new JsonSnippetStore(path);

        var a = store.Upsert(new SnippetEntry("", "beta", "B", "b", UpdatedUtc: 100));
        var b = store.Upsert(new SnippetEntry("", "alpha", "A", "a", UpdatedUtc: 100));
        var c = store.Upsert(new SnippetEntry("", "gamma", "G", "g", UpdatedUtc: 200));
        var d = store.Upsert(new SnippetEntry("", "zeta", "Z", "z", UpdatedUtc: 50));

        store.RecordUse(d.Id, utcSeconds: 50); // UseCount=1, UpdatedUtc=50
        store.RecordUse(c.Id, utcSeconds: 200); // UseCount=1, UpdatedUtc=200

        var ordered = store.GetAll();
        Assert.Equal(new[] { "gamma", "zeta", "alpha", "beta" }, ordered.Select(x => x.Trigger).ToArray());

        // Reload preserves exact order
        var reloaded = new JsonSnippetStore(path);
        Assert.Equal(new[] { "gamma", "zeta", "alpha", "beta" }, reloaded.GetAll().Select(x => x.Trigger).ToArray());
    }

    [Fact]
    public void GetAll_FiltersByCategoryAndSearchAndIgnoresTatCa()
    {
        var store = new JsonSnippetStore(CreateTempPath());

        Assert.Equal(6, store.GetAll(category: null).Count);
        Assert.Equal(6, store.GetAll(category: "").Count);
        Assert.Equal(6, store.GetAll(category: "Tất cả").Count);
        Assert.Equal(6, store.GetAll(category: "tất cả").Count);

        var giaoTiep = store.GetAll(category: "giao tiếp");
        Assert.Equal(2, giaoTiep.Count);
        Assert.All(giaoTiep, x => Assert.Equal("Giao tiếp", x.Category));

        // Search across trigger, title, category, content
        Assert.Single(store.GetAll(search: "quote"));
        Assert.Single(store.GetAll(search: "báo giá"));
        Assert.Equal(3, store.GetAll(search: "CÔNG VIỆC").Count);
        Assert.Single(store.GetAll(search: "敬礼"));

        // Combined filter
        Assert.Single(store.GetAll(category: "Công việc", search: "họp"));
        Assert.Empty(store.GetAll(category: "Giao tiếp", search: "họp"));
    }

    [Fact]
    public void GetCategories_ReturnsDistinctNonEmptyCategoriesSortedAlphabetically()
    {
        var store = new JsonSnippetStore(CreateTempPath());
        store.Upsert(new SnippetEntry("", "addr", "Địa chỉ", "123 Street", Category: "Cá nhân"));

        var categories = store.GetCategories();

        Assert.Equal(5, categories.Count);
        Assert.Equal(new[] { "Chung", "Cá nhân", "Công việc", "Giao tiếp", "Kinh doanh" }, categories.ToArray());
    }

    // -------------------------------------------------------------------------
    // Category Management (Add / Rename / Delete & Backward Compatibility)
    // -------------------------------------------------------------------------

    [Fact]
    public void AddCategory_PersistsEmptyCategoryAcrossReloadTrimsTruncatesAndRejectsInvalidOrDuplicate()
    {
        var path = CreateTempPath();
        var store = new JsonSnippetStore(path);

        var added = store.AddCategory("  Khách hàng VIP  ");
        Assert.Equal("Khách hàng VIP", added);
        Assert.Contains("Khách hàng VIP", store.GetCategories());

        // Surrogate-safe truncation at MaxCategoryLength (32)
        var surrogateInput = new string('A', 31) + "😀tail";
        var truncated = store.AddCategory(surrogateInput);
        Assert.Equal(31, truncated.Length);
        Assert.False(char.IsHighSurrogate(truncated[^1]));

        // Persists across reload even with zero snippets in those categories
        var reloaded = new JsonSnippetStore(path);
        Assert.Contains("Khách hàng VIP", reloaded.GetCategories());
        Assert.Contains(truncated, reloaded.GetCategories());

        // Empty / whitespace rejected
        Assert.Throws<ArgumentException>(() => reloaded.AddCategory(""));
        Assert.Throws<ArgumentException>(() => reloaded.AddCategory("   "));

        // Reserved "All" labels rejected across all 3 languages
        Assert.Throws<ArgumentException>(() => reloaded.AddCategory("Tất cả"));
        Assert.Throws<ArgumentException>(() => reloaded.AddCategory("tất cả"));
        Assert.Throws<ArgumentException>(() => reloaded.AddCategory("All"));
        Assert.Throws<ArgumentException>(() => reloaded.AddCategory("all"));
        Assert.Throws<ArgumentException>(() => reloaded.AddCategory("全部"));

        // Case-insensitive duplicate rejected (including default category)
        Assert.Throws<InvalidOperationException>(() => reloaded.AddCategory("khách hàng vip"));
        Assert.Throws<InvalidOperationException>(() => reloaded.AddCategory("chung"));
    }

    [Fact]
    public void RenameCategory_UpdatesCategoryAndSnippetsAcrossReloadSupportsCaseOnlyAndRejectsInvalid()
    {
        var path = CreateTempPath();
        var store = new JsonSnippetStore(path);

        // Starter store has 3 items in "Công việc"
        var updatedCount = store.RenameCategory("Công việc", "Văn phòng");
        Assert.Equal(3, updatedCount);
        Assert.DoesNotContain("Công việc", store.GetCategories());
        Assert.Contains("Văn phòng", store.GetCategories());
        Assert.Equal(3, store.GetAll(category: "Văn phòng").Count);
        Assert.Empty(store.GetAll(category: "Công việc"));

        // Case-only rename of the same category is allowed
        var caseRenamedCount = store.RenameCategory("văn phòng", "VĂN PHÒNG");
        Assert.Equal(3, caseRenamedCount);
        Assert.Contains("VĂN PHÒNG", store.GetCategories(), StringComparer.Ordinal);
        Assert.All(store.GetAll(category: "VĂN PHÒNG"), item => Assert.Equal("VĂN PHÒNG", item.Category));

        // Persists across reload
        var reloaded = new JsonSnippetStore(path);
        Assert.Contains("VĂN PHÒNG", reloaded.GetCategories(), StringComparer.Ordinal);
        Assert.Equal(3, reloaded.GetAll(category: "VĂN PHÒNG").Count);

        // Rejects renaming default category "Chung"
        Assert.Throws<InvalidOperationException>(() => reloaded.RenameCategory("Chung", "Khác"));
        Assert.Throws<InvalidOperationException>(() => reloaded.RenameCategory("chung", "Khác"));

        // Rejects colliding with another existing category (including "Chung")
        Assert.Throws<InvalidOperationException>(() => reloaded.RenameCategory("VĂN PHÒNG", "giao tiếp"));
        Assert.Throws<InvalidOperationException>(() => reloaded.RenameCategory("VĂN PHÒNG", "chung"));

        // Rejects missing category, empty, or reserved names
        Assert.Throws<InvalidOperationException>(() => reloaded.RenameCategory("Không tồn tại", "Mới"));
        Assert.Throws<ArgumentException>(() => reloaded.RenameCategory("VĂN PHÒNG", "   "));
        Assert.Throws<ArgumentException>(() => reloaded.RenameCategory("VĂN PHÒNG", "All"));
        Assert.Throws<ArgumentException>(() => reloaded.RenameCategory("VĂN PHÒNG", "全部"));
    }

    [Fact]
    public void DeleteCategory_RemovesCategoryMovesSnippetsToDefaultAcrossReloadAndProtectsDefault()
    {
        var path = CreateTempPath();
        var store = new JsonSnippetStore(path);

        // Starter store has 2 items in "Giao tiếp"
        var movedCount = store.DeleteCategory("Giao tiếp");
        Assert.Equal(2, movedCount);
        Assert.DoesNotContain("Giao tiếp", store.GetCategories());
        Assert.Empty(store.GetAll(category: "Giao tiếp"));
        Assert.Equal(SnippetEntry.DefaultCategory, store.GetByTrigger("hi")!.Category);
        Assert.Equal(SnippetEntry.DefaultCategory, store.GetByTrigger("thx")!.Category);

        // Deleting an empty category returns 0 and removes it
        store.AddCategory("Tạm thời");
        Assert.Equal(0, store.DeleteCategory("Tạm thời"));
        Assert.DoesNotContain("Tạm thời", store.GetCategories());

        // Persists across reload
        var reloaded = new JsonSnippetStore(path);
        Assert.DoesNotContain("Giao tiếp", reloaded.GetCategories());
        Assert.DoesNotContain("Tạm thời", reloaded.GetCategories());
        Assert.Equal(SnippetEntry.DefaultCategory, reloaded.GetByTrigger("hi")!.Category);
        Assert.Equal(SnippetEntry.DefaultCategory, reloaded.GetByTrigger("thx")!.Category);

        // Rejects deleting default category "Chung"
        Assert.Throws<InvalidOperationException>(() => reloaded.DeleteCategory("Chung"));
        Assert.Throws<InvalidOperationException>(() => reloaded.DeleteCategory("chung"));

        // Rejects empty / missing category
        Assert.Throws<ArgumentException>(() => reloaded.DeleteCategory("  "));
        Assert.Throws<InvalidOperationException>(() => reloaded.DeleteCategory("Không tồn tại"));
    }

    [Fact]
    public void BackwardCompatibility_LegacyJsonWithoutCategoriesArray_PopulatesCategoriesFromItemsPlusDefault()
    {
        var path = CreateTempPath();
        var legacyJson = """
            {
              "version": 1,
              "seeded": true,
              "items": [
                {
                  "id": "11111111111111111111111111111111",
                  "trigger": "old1",
                  "title": "Legacy Item",
                  "content": "Hello",
                  "category": "Di sản",
                  "useCount": 2,
                  "updatedUtc": 1700000000
                }
              ]
            }
            """;
        File.WriteAllText(path, legacyJson, new UTF8Encoding(false));

        var store = new JsonSnippetStore(path);

        Assert.False(store.RecoveredFromCorruption);
        Assert.Equal(new[] { "Chung", "Di sản" }, store.GetCategories().ToArray());

        // ExportJson includes categories array
        var exported = store.ExportJson();
        Assert.Contains("\"categories\":", exported, StringComparison.Ordinal);
        Assert.Contains("\"Di sản\"", exported, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchForCommand_RanksExactThenPrefixThenContainsWithTieBreakingAndMaxResults()
    {
        var path = CreateTempPath();
        File.WriteAllText(path, """{ "version": 1, "seeded": true, "items": [] }""", new UTF8Encoding(false));
        var store = new JsonSnippetStore(path);

        var exact = store.Upsert(new SnippetEntry("", "hi", "Greeting", "Hello", "Giao tiếp", UpdatedUtc: 10));
        var prefixLow = store.Upsert(new SnippetEntry("", "hi_all", "All", "Hello all", "Giao tiếp", UpdatedUtc: 10));
        var prefixHigh = store.Upsert(new SnippetEntry("", "hi_vip", "VIP", "Hello VIP", "Giao tiếp", UpdatedUtc: 10));
        var containsTrigger = store.Upsert(new SnippetEntry("", "sayhi", "Say", "Body", "Khác", UpdatedUtc: 10));
        var containsTitle = store.Upsert(new SnippetEntry("", "other1", "Say hi there", "Body", "Khác", UpdatedUtc: 10));
        var containsContent = store.Upsert(new SnippetEntry("", "other2", "Note", "Contains HI text", "Khác", UpdatedUtc: 10));
        var unrelated = store.Upsert(new SnippetEntry("", "bye", "Goodbye", "See you", "Khác", UpdatedUtc: 10));

        // Give containsTrigger highest usage so we verify tiers beat raw UseCount
        for (var i = 0; i < 10; i++)
        {
            store.RecordUse(containsTrigger.Id, utcSeconds: 500 + i);
        }

        // Give prefixHigh higher usage than prefixLow
        store.RecordUse(prefixHigh.Id, utcSeconds: 300);
        store.RecordUse(prefixHigh.Id, utcSeconds: 301);
        store.RecordUse(prefixLow.Id, utcSeconds: 200);

        // Give containsContent higher usage than containsTitle
        store.RecordUse(containsContent.Id, utcSeconds: 400);

        var results = store.SearchForCommand("/HI");
        Assert.Equal(
            new[] { exact.Trigger, prefixHigh.Trigger, prefixLow.Trigger, containsTrigger.Trigger, containsContent.Trigger, containsTitle.Trigger },
            results.Select(x => x.Trigger).ToArray());
        Assert.DoesNotContain(results, x => x.Trigger == unrelated.Trigger);

        // Empty / slash-only query returns top items in default snapshot order capped by maxResults
        var topTwo = store.SearchForCommand(" / ", maxResults: 2);
        Assert.Equal(new[] { containsTrigger.Trigger, prefixHigh.Trigger }, topTwo.Select(x => x.Trigger).ToArray());
        Assert.Empty(store.SearchForCommand("hi", maxResults: 0));

        // Leading slash followed by whitespace trims cleanly to match trigger
        var spacedSlash = store.SearchForCommand("/ hi", maxResults: 3);
        Assert.Equal(exact.Trigger, spacedSlash[0].Trigger);
        Assert.Equal(3, spacedSlash.Count);
    }

    // -------------------------------------------------------------------------
    // Import/Export JSON
    // -------------------------------------------------------------------------

    [Fact]
    public void ExportAndImportJson_SupportsEnvelopeAndBareArrayMergesByTriggerAndSkipsInvalidRows()
    {
        var sourcePath = CreateTempPath("source.json");
        var targetPath = CreateTempPath("target.json");

        var source = new JsonSnippetStore(sourcePath);
        source.Upsert(new SnippetEntry("", "custom1", "Mẫu tùy chỉnh", "Dòng 1\nDòng 2", "Tùy chỉnh"));
        var exportedJson = source.ExportJson();

        // Target already has seeded 'hi' with UseCount = 3
        var target = new JsonSnippetStore(targetPath);
        var originalHi = target.GetByTrigger("hi")!;
        target.RecordUse(originalHi.Id, 100);
        target.RecordUse(originalHi.Id, 101);
        target.RecordUse(originalHi.Id, 102);

        // Envelope import with BOM
        var importedFromEnvelope = target.ImportJson("\uFEFF" + exportedJson);
        Assert.Equal(7, importedFromEnvelope);
        Assert.Equal(7, target.GetAll().Count);
        Assert.Equal("Dòng 1\nDòng 2", target.GetByTrigger("custom1")!.Content);

        // Existing 'hi' preserved Id and UseCount
        var hiAfterEnvelope = target.GetByTrigger("hi")!;
        Assert.Equal(originalHi.Id, hiAfterEnvelope.Id);
        Assert.Equal(3, hiAfterEnvelope.UseCount);

        // Bare JSON array with invalid rows mixed in
        var bareArrayJson = """
            [
              { "trigger": "/HI", "title": "Chào mới", "content": "您好！\r\n新内容", "category": "Giao tiếp" },
              { "trigger": "///", "title": "Invalid trigger", "content": "Skip me" },
              { "trigger": "notitle", "title": "   ", "content": "Skip me" },
              { "trigger": "nocontent", "title": "Title", "content": "" },
              "not-an-object",
              { "trigger": 12345, "title": "Wrong type", "content": "Skip me" },
              { "trigger": "bare_new", "title": "Từ mảng", "content": "Nội dung mới" }
            ]
            """;

        var importedFromBare = target.ImportJson(bareArrayJson);
        Assert.Equal(2, importedFromBare);
        Assert.Equal(8, target.GetAll().Count);

        var hiMerged = target.GetByTrigger("hi")!;
        Assert.Equal(originalHi.Id, hiMerged.Id);
        Assert.Equal(3, hiMerged.UseCount);
        Assert.Equal("Chào mới", hiMerged.Title);
        Assert.Equal("您好！\n新内容", hiMerged.Content);

        var bareNew = target.GetByTrigger("bare_new")!;
        Assert.Equal("Chung", bareNew.Category);

        // Persists across reload
        var reloaded = new JsonSnippetStore(targetPath);
        Assert.Equal(8, reloaded.GetAll().Count);
        Assert.Equal("Chào mới", reloaded.GetByTrigger("hi")!.Title);

        // Empty / whitespace / BOM-only JSON returns 0; malformed JSON throws JsonException without altering store
        Assert.Equal(0, target.ImportJson("   "));
        Assert.Equal(0, target.ImportJson("\uFEFF"));
        Assert.Equal(0, target.ImportJson("\uFEFF   "));
        Assert.ThrowsAny<JsonException>(() => target.ImportJson("{ invalid json"));
        Assert.Equal(8, target.GetAll().Count);
    }

    [Fact]
    public void ImportJsonAndCsv_DuplicateTriggersWithinSingleBatch_LastWriteWinsWithoutDuplicates()
    {
        var path = CreateTempPath();
        File.WriteAllText(path, """{ "version": 1, "seeded": true, "items": [] }""", new UTF8Encoding(false));
        var store = new JsonSnippetStore(path);

        var dupJson = """
            [
              { "trigger": "dup", "title": "First", "content": "Body 1", "category": "Cat1" },
              { "trigger": "/DUP", "title": "Second", "content": "Body 2", "category": "Cat2" }
            ]
            """;

        var jsonCount = store.ImportJson(dupJson);
        Assert.Equal(2, jsonCount);
        Assert.Single(store.GetAll());
        var afterJson = store.GetByTrigger("dup")!;
        Assert.Equal("Second", afterJson.Title);
        Assert.Equal("Body 2", afterJson.Content);
        Assert.Equal("Cat2", afterJson.Category);

        var dupCsv = """
            trigger,title,content,category
            csvdup,First Csv,Csv Body 1,C1
            /CSVDUP,Last Csv,Csv Body 2,C2
            """;

        var csvCount = store.ImportCsv(dupCsv);
        Assert.Equal(2, csvCount);
        Assert.Equal(2, store.GetAll().Count);
        var afterCsv = store.GetByTrigger("csvdup")!;
        Assert.Equal("Last Csv", afterCsv.Title);
        Assert.Equal("Csv Body 2", afterCsv.Content);
        Assert.Equal("C2", afterCsv.Category);

        Assert.Equal(0, store.ImportCsv("\uFEFF"));
        Assert.Equal(0, store.ImportCsv("\uFEFF   "));
    }

    // -------------------------------------------------------------------------
    // Import/Export CSV (RFC 4180 multiline-safe)
    // -------------------------------------------------------------------------

    [Fact]
    public void ExportAndImportCsv_RoundTripsMultilineQuotesCommasHandlesOptionalHeaderAndMergesByTrigger()
    {
        var sourcePath = CreateTempPath("csv_src.json");
        var targetPath = CreateTempPath("csv_dst.json");

        var source = new JsonSnippetStore(sourcePath);
        source.Upsert(new SnippetEntry(
            "",
            "complex",
            "Báo giá, \"ưu đãi\"",
            "Xin chào, \"Quý khách\"\nDòng 2: 报价单\n{cursor}",
            "Kinh doanh"));

        var csv = source.ExportCsv();
        Assert.StartsWith("trigger,title,content,category\r\n", csv, StringComparison.Ordinal);

        var target = new JsonSnippetStore(targetPath);
        var existingHi = target.GetByTrigger("hi")!;
        target.RecordUse(existingHi.Id, 200);

        // Import exported CSV with BOM + invalid rows appended
        var augmentedCsv = "\uFEFF" + csv
            + "\r\n\r\n"
            + ",missing_trigger,body,cat\r\n"
            + "missing_title,,body,cat\r\n"
            + "missing_content,title,,cat\r\n"
            + "too_few_cols,only_two\r\n";

        var imported = target.ImportCsv(augmentedCsv);
        Assert.Equal(7, imported);

        var complex = target.GetByTrigger("complex")!;
        Assert.Equal("Báo giá, \"ưu đãi\"", complex.Title);
        Assert.Equal("Xin chào, \"Quý khách\"\nDòng 2: 报价单\n{cursor}", complex.Content);
        Assert.Equal("Kinh doanh", complex.Category);

        var hiAfterCsv = target.GetByTrigger("hi")!;
        Assert.Equal(existingHi.Id, hiAfterCsv.Id);
        Assert.Equal(1, hiAfterCsv.UseCount);

        // Header-less CSV with optional 4th column omitted
        var headerlessCsv = "/no_header,Tiêu đề không header,\"Dòng A\r\nDòng B\"";
        Assert.Equal(1, target.ImportCsv(headerlessCsv));

        var noHeader = target.GetByTrigger("no_header")!;
        Assert.Equal("Tiêu đề không header", noHeader.Title);
        Assert.Equal("Dòng A\nDòng B", noHeader.Content);
        Assert.Equal("Chung", noHeader.Category);

        // Persisted cleanly
        var reloaded = new JsonSnippetStore(targetPath);
        Assert.Equal(8, reloaded.GetAll().Count);
        Assert.Equal(complex.Content, reloaded.GetByTrigger("complex")!.Content);

        Assert.Equal(0, target.ImportCsv("   "));
    }

    // -------------------------------------------------------------------------
    // Thread safety & atomic writes
    // -------------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentReadsAndWrites_RemainConsistentAndLeaveNoTempFiles()
    {
        var path = CreateTempPath("concurrent.json");
        var store = new JsonSnippetStore(path);

        using var cts = new CancellationTokenSource();
        var writerTasks = Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 15; i++)
            {
                var saved = store.Upsert(new SnippetEntry(
                    "",
                    $"w{worker}_{i}",
                    $"Worker {worker} #{i}",
                    $"Content {worker}-{i}",
                    "Stress"));
                store.RecordUse(saved.Id);
            }
        })).ToArray();

        var readerTasks = Enumerable.Range(0, 4).Select(readerIndex => Task.Run(() =>
        {
            while (!cts.Token.IsCancellationRequested)
            {
                var all = store.GetAll();
                var found = store.SearchForCommand("w", maxResults: 20);
                var cats = store.GetCategories();
                Assert.True(all.Count >= 6);
                Assert.True(found.Count <= 20);
                Assert.NotEmpty(cats);
            }
        })).ToArray();

        await Task.WhenAll(writerTasks);
        cts.Cancel();
        await Task.WhenAll(readerTasks);

        Assert.Equal(6 + 4 * 15, store.GetAll().Count);

        // Verify no stray .tmp files left behind
        var dir = Path.GetDirectoryName(path)!;
        var tmpFiles = Directory.GetFiles(dir, "*.tmp");
        Assert.Empty(tmpFiles);

        // Verify final file on disk parses cleanly
        var reloaded = new JsonSnippetStore(path);
        Assert.False(reloaded.RecoveredFromCorruption);
        Assert.Equal(6 + 4 * 15, reloaded.GetAll().Count);
    }

    private static void AssertStarter(
        ISnippetStore store,
        string trigger,
        string expectedCategory,
        string expectedTitle,
        string expectedContent)
    {
        var item = store.GetByTrigger(trigger);
        Assert.NotNull(item);
        Assert.Equal(expectedCategory, item.Category);
        Assert.Equal(expectedTitle, item.Title);
        Assert.Equal(expectedContent, item.Content);
    }
}
