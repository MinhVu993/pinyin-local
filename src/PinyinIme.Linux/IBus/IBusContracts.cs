using Tmds.DBus;

namespace PinyinIme.Linux.IBus;

/// <summary>
/// D-Bus interface for <c>org.freedesktop.IBus.Factory</c>.
/// </summary>
[DBusInterface("org.freedesktop.IBus.Factory")]
public interface IIBusFactory : IDBusObject
{
    Task<ObjectPath> CreateEngineAsync(string engineName);
}

/// <summary>
/// D-Bus interface for <c>org.freedesktop.IBus.Engine</c>.
/// </summary>
[DBusInterface("org.freedesktop.IBus.Engine")]
public interface IIBusEngine : IDBusObject
{
    Task<bool> ProcessKeyEventAsync(uint keyval, uint keycode, uint state);
    Task FocusInAsync();
    Task FocusOutAsync();
    Task ResetAsync();
    Task EnableAsync();
    Task DisableAsync();
    Task PageUpAsync();
    Task PageDownAsync();
    Task CursorUpAsync();
    Task CursorDownAsync();
    Task CandidateClickedAsync(uint index, uint button, uint state);

    // Outbound IBus signals emitted by the engine
    Task<IDisposable> WatchCommitTextAsync(Action<object> handler);
    Task<IDisposable> WatchForwardKeyEventAsync(Action<(uint keyval, uint keycode, uint state)> handler);
    Task<IDisposable> WatchUpdatePreeditTextAsync(Action<(object text, uint cursorPos, bool visible)> handler);
    Task<IDisposable> WatchHidePreeditTextAsync(Action handler);
    Task<IDisposable> WatchUpdateLookupTableAsync(Action<(object lookupTable, bool visible)> handler);
    Task<IDisposable> WatchHideLookupTableAsync(Action handler);
}

/// <summary>
/// Helpers for building standard IBus D-Bus wire structs (<c>IBusText</c>, <c>IBusAttrList</c>, <c>IBusLookupTable</c>).
/// </summary>
public static class IBusWireFactory
{
    private static readonly IDictionary<string, object> EmptyAttachments =
        new Dictionary<string, object>(0, StringComparer.Ordinal);

    private static readonly object EmptyAttrList =
        ("IBusAttrList", EmptyAttachments, Array.Empty<object>());

    /// <summary>
    /// Creates an <c>IBusText</c> D-Bus struct: <c>(sa{sv}sv)</c>.
    /// </summary>
    public static object CreateText(string text) =>
        ("IBusText", EmptyAttachments, text ?? string.Empty, EmptyAttrList);

    /// <summary>
    /// Creates an <c>IBusLookupTable</c> D-Bus struct: <c>(sa{sv}uubbiavav)</c>.
    /// </summary>
    public static object CreateLookupTable(
        IReadOnlyList<string> candidates,
        uint pageSize,
        uint cursorPos,
        bool cursorVisible = true,
        bool round = false,
        int orientation = 1)
    {
        var candidateTexts = new object[candidates.Count];
        var labelTexts = new object[candidates.Count];

        for (var i = 0; i < candidates.Count; i++)
        {
            candidateTexts[i] = CreateText(candidates[i]);
            labelTexts[i] = CreateText((i + 1).ToString());
        }

        return (
            "IBusLookupTable",
            EmptyAttachments,
            pageSize,
            cursorPos,
            cursorVisible,
            round,
            orientation,
            candidateTexts,
            labelTexts);
    }
}
