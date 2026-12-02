using PinyinIme.Core.Models;

namespace PinyinIme.Core.Storage;

/// <summary>
/// Thread-safe persistence and query contract for reusable text snippets.
/// </summary>
public interface ISnippetStore
{
    string FilePath { get; }
    bool RecoveredFromCorruption { get; }
    string? BackupFilePath { get; }

    IReadOnlyList<SnippetEntry> GetAll(string? category = null, string? search = null);
    IReadOnlyList<SnippetEntry> SearchForCommand(string query, int maxResults = 50);
    IReadOnlyList<string> GetCategories();
    string AddCategory(string name);
    int RenameCategory(string oldName, string newName);
    int DeleteCategory(string name);
    SnippetEntry? GetById(string id);
    SnippetEntry? GetByTrigger(string trigger);

    SnippetEntry Upsert(SnippetEntry entry);
    bool Delete(string id);
    void RecordUse(string id, long? utcSeconds = null);

    int ImportJson(string jsonContent);
    string ExportJson();
    int ImportCsv(string csvContent);
    string ExportCsv();
}
