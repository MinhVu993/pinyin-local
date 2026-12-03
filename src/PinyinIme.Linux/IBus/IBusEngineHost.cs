using System.Diagnostics;
using System.Text;
using PinyinIme.Core.Engine;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;
using PinyinIme.Linux.Services;
using Tmds.DBus;

namespace PinyinIme.Linux.IBus;

/// <summary>
/// Headless IBus D-Bus engine host for Pinyin VG on Linux.
/// Connects to the active IBus daemon, exports <c>org.freedesktop.IBus.Factory</c> and
/// <c>org.freedesktop.IBus.Engine</c>, and delegates all IME logic to <c>PinyinIme.Core</c>.
/// </summary>
public sealed class IBusEngineHost : IAsyncDisposable
{
    public const string ServiceName = "org.freedesktop.IBus.PinyinVG";
    public static readonly ObjectPath FactoryPath = new("/org/freedesktop/IBus/Factory");
    public static readonly ObjectPath EnginePath = new("/org/freedesktop/IBus/Engine/PinyinVG/1");

    private Connection? _connection;
    private DictionaryRepository? _dictionary;
    private UserLexiconStore? _userLexicon;
    private JsonTypingStatsStore? _typingStats;
    private LinuxCommitBridgeServer? _commitBridgeServer;

    public static async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var address = DiscoverIBusAddress();
        if (string.IsNullOrWhiteSpace(address))
        {
            Console.Error.WriteLine("[PinyinVG] Could not discover IBus D-Bus address ($IBUS_ADDRESS or ~/.config/ibus/bus/*).");
            return 1;
        }

        await using var host = new IBusEngineHost();
        await host.StartAsync(address, cancellationToken).ConfigureAwait(false);

        using var tcsRegistration = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            tcsRegistration.Cancel();
        };

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, tcsRegistration.Token);
        try
        {
            await Task.Delay(Timeout.Infinite, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }

        return 0;
    }

    public async Task StartAsync(string dbusAddress, CancellationToken cancellationToken = default)
    {
        var settingsPath = SettingsStore.DefaultFilePath;
        var dataDir = Path.GetDirectoryName(settingsPath)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PinyinIme");
        Directory.CreateDirectory(dataDir);

        var settingsStore = new SettingsStore(settingsPath);
        var (settings, _, _) = settingsStore.Load();

        var dictPath = ResolveDictionaryPath();
        _dictionary = new DictionaryRepository(dictPath);
        _userLexicon = new UserLexiconStore(Path.Combine(dataDir, "user_lexicon.db"));
        var snippetStore = new JsonSnippetStore(JsonSnippetStore.DefaultFilePath);
        _typingStats = new JsonTypingStatsStore(JsonTypingStatsStore.DefaultFilePath);
        var scriptConverter = new ScriptConverter();

        var candidateEngine = new CandidateEngine(_dictionary, _userLexicon, scriptConverter);
        var punctuationMapper = new PunctuationMapper();
        var session = new InputSession(
            candidateEngine,
            punctuationMapper,
            settings,
            InputLanguageMode.Chinese,
            snippetStore);

        var engine = new PinyinIBusEngine(
            EnginePath,
            session,
            settingsStore,
            settingsPath,
            _userLexicon,
            snippetStore,
            _typingStats);

        var factory = new PinyinIBusFactory(FactoryPath, EnginePath);

        _connection = new Connection(dbusAddress);
        await _connection.ConnectAsync().ConfigureAwait(false);
        await _connection.RegisterObjectAsync(factory).ConfigureAwait(false);
        await _connection.RegisterObjectAsync(engine).ConfigureAwait(false);
        await _connection.RegisterServiceAsync(ServiceName).ConfigureAwait(false);

        try
        {
            _commitBridgeServer = new LinuxCommitBridgeServer(engine.CommitExternalText);
            _commitBridgeServer.Start();
        }
        catch
        {
            // Non-fatal: IBus typing still works even if UDS bridge cannot bind.
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    public static string? DiscoverIBusAddress()
    {
        var envAddress = Environment.GetEnvironmentVariable("IBUS_ADDRESS");
        if (!string.IsNullOrWhiteSpace(envAddress))
        {
            return envAddress.Trim();
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            return null;
        }

        var busDir = Path.Combine(home, ".config", "ibus", "bus");
        if (!Directory.Exists(busDir))
        {
            return null;
        }

        var machineId = ReadMachineId();
        var display = Environment.GetEnvironmentVariable("DISPLAY") ?? ":0";
        var displayNum = display.TrimStart(':').Split('.')[0];

        if (!string.IsNullOrWhiteSpace(machineId))
        {
            var exactFile = Path.Combine(busDir, $"{machineId}-unix-{displayNum}");
            var parsed = ParseIBusAddressFile(exactFile);
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                return parsed;
            }
        }

        // Fallback: inspect the most recently modified bus file in ~/.config/ibus/bus/
        var files = Directory.GetFiles(busDir)
            .OrderByDescending(File.GetLastWriteTimeUtc);

        foreach (var file in files)
        {
            var parsed = ParseIBusAddressFile(file);
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static string? ReadMachineId()
    {
        string[] candidates = ["/etc/machine-id", "/var/lib/dbus/machine-id"];
        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                var content = File.ReadAllText(path).Trim();
                if (!string.IsNullOrWhiteSpace(content))
                {
                    return content;
                }
            }
        }

        return null;
    }

    private static string? ParseIBusAddressFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        foreach (var rawLine in File.ReadLines(filePath))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("IBUS_ADDRESS=", StringComparison.Ordinal))
            {
                var value = line["IBUS_ADDRESS=".Length..].Trim().Trim('\'', '"');
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string ResolveDictionaryPath()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "data", "pinyin_dict.db"),
            "/usr/share/pinyin-vg/data/pinyin_dict.db",
            Path.Combine(baseDir, "pinyin_dict.db")
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return candidates[0];
    }

    public async ValueTask DisposeAsync()
    {
        if (_commitBridgeServer is not null)
        {
            await _commitBridgeServer.DisposeAsync().ConfigureAwait(false);
            _commitBridgeServer = null;
        }

        _connection?.Dispose();
        _typingStats?.Dispose();
        _userLexicon?.Dispose();
        _dictionary?.Dispose();
    }

    private sealed class PinyinIBusFactory : IIBusFactory
    {
        private readonly ObjectPath _enginePath;

        public ObjectPath ObjectPath { get; }

        public PinyinIBusFactory(ObjectPath factoryPath, ObjectPath enginePath)
        {
            ObjectPath = factoryPath;
            _enginePath = enginePath;
        }

        public Task<ObjectPath> CreateEngineAsync(string engineName)
        {
            _ = engineName;
            return Task.FromResult(_enginePath);
        }
    }

    private sealed class PinyinIBusEngine : IIBusEngine
    {
        private readonly object _sessionLock = new();
        private readonly InputSession _session;
        private readonly SettingsStore _settingsStore;
        private readonly string _settingsFilePath;
        private readonly IUserLexiconStore _userLexicon;
        private readonly ISnippetStore _snippetStore;
        private readonly ITypingStatsStore _typingStats;

        private DateTime _lastSettingsWriteUtc;
        private Action<object>? _onCommitText;
        private Action<(uint keyval, uint keycode, uint state)>? _onForwardKeyEvent;
        private Action<(object text, uint cursorPos, bool visible)>? _onUpdatePreeditText;
        private Action? _onHidePreeditText;
        private Action<(object lookupTable, bool visible)>? _onUpdateLookupTable;
        private Action? _onHideLookupTable;

        public ObjectPath ObjectPath { get; }

        public PinyinIBusEngine(
            ObjectPath objectPath,
            InputSession session,
            SettingsStore settingsStore,
            string settingsFilePath,
            IUserLexiconStore userLexicon,
            ISnippetStore snippetStore,
            ITypingStatsStore typingStats)
        {
            ObjectPath = objectPath;
            _session = session;
            _settingsStore = settingsStore;
            _settingsFilePath = settingsFilePath;
            _userLexicon = userLexicon;
            _snippetStore = snippetStore;
            _typingStats = typingStats;
            _lastSettingsWriteUtc = File.Exists(settingsFilePath)
                ? File.GetLastWriteTimeUtc(settingsFilePath)
                : DateTime.MinValue;
        }

        public Task<bool> ProcessKeyEventAsync(uint keyval, uint keycode, uint state)
        {
            var keyEvent = KeySymMapper.Map(keyval, keycode, state);

            // Global tool hotkeys: Ctrl+Shift+H (Handwriting), Ctrl+Shift+V (Voice), Ctrl+Shift+P (Snippet Palette), Ctrl+Shift+T (Translate)
            if (keyEvent.IsKeyDown && keyEvent.CtrlPressed && keyEvent.ShiftPressed && !keyEvent.AltPressed && !keyEvent.WinPressed)
            {
                var toolArg = keyEvent.Key switch
                {
                    ImeKey.H => "--handwriting",
                    ImeKey.V => "--voice",
                    ImeKey.P => "--palette",
                    ImeKey.T => "--translate",
                    _ => null
                };

                if (toolArg is not null)
                {
                    LaunchDetachedTool(toolArg);
                    return Task.FromResult(true);
                }
            }

            InputResult result;
            UserSettings currentSettings;

            lock (_sessionLock)
            {
                result = _session.HandleKey(keyEvent);
                currentSettings = _session.Settings;
            }

            ApplyResult(result, currentSettings);
            return Task.FromResult(result.Handled);
        }

        public void CommitExternalText(string text, int cursorLeftSteps)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            _onCommitText?.Invoke(IBusWireFactory.CreateText(text));

            for (var i = 0; i < cursorLeftSteps; i++)
            {
                _onForwardKeyEvent?.Invoke((KeySymMapper.KeySymLeft, 0u, 0u));
            }
        }

        private static void LaunchDetachedTool(string argument)
        {
            try
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = argument,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                Process.Start(psi);
            }
            catch
            {
                // Best-effort tool launch.
            }
        }

        public Task FocusInAsync()
        {
            TryReloadSettingsIfChanged();
            return Task.CompletedTask;
        }

        public Task FocusOutAsync()
        {
            CancelAndHide();
            return Task.CompletedTask;
        }

        public Task ResetAsync()
        {
            CancelAndHide();
            return Task.CompletedTask;
        }

        public Task EnableAsync()
        {
            TryReloadSettingsIfChanged();
            return Task.CompletedTask;
        }

        public Task DisableAsync()
        {
            CancelAndHide();
            return Task.CompletedTask;
        }

        public Task PageUpAsync()
        {
            InputResult result;
            UserSettings settings;
            lock (_sessionLock)
            {
                result = _session.PreviousPage();
                settings = _session.Settings;
            }

            ApplyResult(result, settings);
            return Task.CompletedTask;
        }

        public Task PageDownAsync()
        {
            InputResult result;
            UserSettings settings;
            lock (_sessionLock)
            {
                result = _session.NextPage();
                settings = _session.Settings;
            }

            ApplyResult(result, settings);
            return Task.CompletedTask;
        }

        public Task CursorUpAsync()
        {
            return ProcessKeyEventAsync(KeySymMapper.KeySymUp, 0, 0);
        }

        public Task CursorDownAsync()
        {
            return ProcessKeyEventAsync(KeySymMapper.KeySymDown, 0, 0);
        }

        public Task CandidateClickedAsync(uint index, uint button, uint state)
        {
            _ = button;
            _ = state;

            InputResult result;
            UserSettings settings;
            lock (_sessionLock)
            {
                result = _session.SelectCandidateOnPage((int)index);
                settings = _session.Settings;
            }

            ApplyResult(result, settings);
            return Task.CompletedTask;
        }

        public Task<IDisposable> WatchCommitTextAsync(Action<object> handler)
        {
            _onCommitText = handler;
            return Task.FromResult<IDisposable>(new SignalSubscription(() => _onCommitText = null));
        }

        public Task<IDisposable> WatchForwardKeyEventAsync(Action<(uint keyval, uint keycode, uint state)> handler)
        {
            _onForwardKeyEvent = handler;
            return Task.FromResult<IDisposable>(new SignalSubscription(() => _onForwardKeyEvent = null));
        }

        public Task<IDisposable> WatchUpdatePreeditTextAsync(Action<(object text, uint cursorPos, bool visible)> handler)
        {
            _onUpdatePreeditText = handler;
            return Task.FromResult<IDisposable>(new SignalSubscription(() => _onUpdatePreeditText = null));
        }

        public Task<IDisposable> WatchHidePreeditTextAsync(Action handler)
        {
            _onHidePreeditText = handler;
            return Task.FromResult<IDisposable>(new SignalSubscription(() => _onHidePreeditText = null));
        }

        public Task<IDisposable> WatchUpdateLookupTableAsync(Action<(object lookupTable, bool visible)> handler)
        {
            _onUpdateLookupTable = handler;
            return Task.FromResult<IDisposable>(new SignalSubscription(() => _onUpdateLookupTable = null));
        }

        public Task<IDisposable> WatchHideLookupTableAsync(Action handler)
        {
            _onHideLookupTable = handler;
            return Task.FromResult<IDisposable>(new SignalSubscription(() => _onHideLookupTable = null));
        }

        private void CancelAndHide()
        {
            lock (_sessionLock)
            {
                _session.CancelComposition();
            }

            _onHidePreeditText?.Invoke();
            _onHideLookupTable?.Invoke();
        }

        private void TryReloadSettingsIfChanged()
        {
            try
            {
                if (!File.Exists(_settingsFilePath))
                {
                    return;
                }

                var writeUtc = File.GetLastWriteTimeUtc(_settingsFilePath);
                if (writeUtc <= _lastSettingsWriteUtc)
                {
                    return;
                }

                var (loaded, _, _) = _settingsStore.Load();
                lock (_sessionLock)
                {
                    _session.UpdateSettings(loaded);
                }

                _lastSettingsWriteUtc = writeUtc;
            }
            catch
            {
                // Keep existing in-memory settings on transient read errors.
            }
        }

        private void ApplyResult(InputResult result, UserSettings settings)
        {
            if (!string.IsNullOrEmpty(result.CommitText))
            {
                _onCommitText?.Invoke(IBusWireFactory.CreateText(result.CommitText));

                for (var i = 0; i < result.CursorLeftSteps; i++)
                {
                    _onForwardKeyEvent?.Invoke((KeySymMapper.KeySymLeft, 0u, 0u));
                }
            }

            var preedit = string.Concat(result.PendingCommittedText, result.CompositionDisplay);
            if (!string.IsNullOrEmpty(preedit))
            {
                _onUpdatePreeditText?.Invoke((IBusWireFactory.CreateText(preedit), (uint)preedit.Length, true));
            }
            else
            {
                _onHidePreeditText?.Invoke();
            }

            if (result.ShowPopup && result.PageCandidates.Count > 0)
            {
                var formatted = new string[result.PageCandidates.Count];
                for (var i = 0; i < result.PageCandidates.Count; i++)
                {
                    formatted[i] = FormatCandidateLabel(result.PageCandidates[i], settings);
                }

                var cursorPos = (uint)Math.Clamp(result.SelectedIndexOnPage, 0, formatted.Length - 1);
                var table = IBusWireFactory.CreateLookupTable(
                    formatted,
                    (uint)Math.Max(1, settings.PageSize),
                    cursorPos,
                    cursorVisible: true,
                    round: false,
                    orientation: 1);

                _onUpdateLookupTable?.Invoke((table, true));
            }
            else
            {
                _onHideLookupTable?.Invoke();
            }

            var hasStatsToRecord = settings.EnableTypingStats && !string.IsNullOrEmpty(result.CommitText);
            if ((result.LearnedItems is { Count: > 0 } && settings.EnableLearning) ||
                !string.IsNullOrEmpty(result.UsedSnippetId) ||
                hasStatsToRecord)
            {
                var learned = result.LearnedItems;
                var enableLearning = settings.EnableLearning;
                var snippetId = result.UsedSnippetId;
                var commitText = result.CommitText;
                var isFirstCandidate = result.CommittedFirstCandidate;

                _ = Task.Run(() =>
                {
                    try
                    {
                        if (enableLearning && learned is { Count: > 0 })
                        {
                            foreach (var (phrase, pinyinPlain) in learned)
                            {
                                _userLexicon.RecordUsage(phrase, pinyinPlain);
                            }
                        }

                        if (!string.IsNullOrEmpty(snippetId))
                        {
                            _snippetStore.RecordUse(snippetId);
                        }

                        if (hasStatsToRecord && !string.IsNullOrEmpty(commitText))
                        {
                            if (!string.IsNullOrEmpty(snippetId))
                            {
                                _typingStats.RecordSnippetCommit(commitText.Length, triggerChars: 3);
                            }
                            else
                            {
                                var hanziCount = JsonTypingStatsStore.CountHanziChars(commitText);
                                if (hanziCount > 0)
                                {
                                    var keystrokes = Math.Max(hanziCount, commitText.Length);
                                    _typingStats.RecordPinyinCommit(hanziCount, keystrokes, isFirstCandidate);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Best-effort background persistence.
                    }
                });
            }
        }

        public static string FormatCandidateLabel(Candidate candidate, UserSettings settings)
        {
            if (settings.DisplayMode == CandidateDisplayMode.Compact)
            {
                return candidate.DisplayText;
            }

            var sb = new StringBuilder(candidate.DisplayText);
            var glossParts = new List<string>(3);

            if (settings.ShowPinyinTone && !string.IsNullOrWhiteSpace(candidate.PinyinTone))
            {
                glossParts.Add(candidate.PinyinTone);
            }

            if (settings.ShowHanViet && !string.IsNullOrWhiteSpace(candidate.HanViet))
            {
                glossParts.Add(candidate.HanViet);
            }

            if (settings.ShowVietnameseMeaning && !string.IsNullOrWhiteSpace(candidate.MeaningVi))
            {
                glossParts.Add(candidate.MeaningVi);
            }

            if (glossParts.Count > 0)
            {
                sb.Append("  [");
                sb.Append(string.Join(" · ", glossParts));
                sb.Append(']');
            }

            return sb.ToString();
        }

        private sealed class SignalSubscription : IDisposable
        {
            private readonly Action _onDispose;

            public SignalSubscription(Action onDispose) => _onDispose = onDispose;

            public void Dispose() => _onDispose();
        }
    }
}
