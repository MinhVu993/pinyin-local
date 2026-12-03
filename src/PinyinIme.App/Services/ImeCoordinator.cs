using System.IO;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using PinyinIme.App.Localization;
using PinyinIme.App.Native;
using PinyinIme.App.ViewModels;
using PinyinIme.App.Views;
using PinyinIme.Core.Engine;
using PinyinIme.Core.Handwriting;
using PinyinIme.Core.Models;
using PinyinIme.Core.Services;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.App.Services;

public sealed class ImeCoordinator : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _releaseSingleInstanceForElevation;
    private readonly Func<bool> _reacquireSingleInstanceAfterCancel;
    private readonly Action _requestShutdown;

    private readonly object _sessionLock = new();
    private readonly SettingsStore _settingsStore = new(SettingsStore.DefaultFilePath);
    private readonly StartupService _startupService = new();
    private readonly CaretLocator _caretLocator = new();
    private readonly UnicodeTextInjector _textInjector = new();
    private readonly KeyboardHookService _keyboardHook = new();
    private readonly MouseFocusMonitor _focusMonitor = new();

    private readonly Channel<(string Phrase, string PinyinPlain)> _learningChannel =
        Channel.CreateUnbounded<(string Phrase, string PinyinPlain)>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

    private readonly Channel<string> _snippetUseChannel =
        Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

    private readonly Channel<Action<ITypingStatsStore>> _statsChannel =
        Channel.CreateUnbounded<Action<ITypingStatsStore>>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

    private UserSettings _settings = new();
    private DictionaryRepository? _dictionary;
    private UserLexiconStore? _userLexicon;
    private JsonSnippetStore? _snippetStore;
    private JsonTypingStatsStore? _typingStats;
    private ScriptConverter? _scriptConverter;
    private InputSession? _inputSession;
    private CandidateWindow? _candidateWindow;
    private TrayIconController? _trayIcon;
    private SettingsViewModel? _settingsViewModel;
    private SettingsWindow? _settingsWindow;
    private HandwritingRecognizer? _handwritingRecognizer;
    private HandwritingWindow? _handwritingWindow;
    private VoiceRecognitionService? _voiceService;
    private VoiceWindow? _voiceWindow;
    private HoverTranslateService? _hoverTranslateService;
    private HanziLookupService? _hanziLookupService;
    private OnlineSentenceTranslator? _onlineTranslator;
    private QuickTranslateWindow? _quickTranslateWindow;
    private IntPtr _quickTranslateHwnd;
    private readonly uint _currentProcessId = (uint)Environment.ProcessId;
    private SnippetPaletteWindow? _snippetPaletteWindow;
    private IntPtr _snippetPaletteHwnd;
    private IntPtr _paletteTargetHwnd;
    private IntPtr _lastExternalForegroundHwnd;
    private Task? _learningTask;
    private Task? _snippetUseTask;
    private Task? _statsTask;

    private long _popupRenderSeq;
    private long _paletteCommitSeq;
    private bool _uipiHintShown;
    private bool _traditionalWarmupStarted;
    private volatile bool _enableTypingStats = true;
    private volatile bool _disposed;

    public ImeCoordinator(
        Dispatcher dispatcher,
        Action releaseSingleInstanceForElevation,
        Func<bool> reacquireSingleInstanceAfterCancel,
        Action requestShutdown)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _releaseSingleInstanceForElevation = releaseSingleInstanceForElevation ?? throw new ArgumentNullException(nameof(releaseSingleInstanceForElevation));
        _reacquireSingleInstanceAfterCancel = reacquireSingleInstanceAfterCancel ?? throw new ArgumentNullException(nameof(reacquireSingleInstanceAfterCancel));
        _requestShutdown = requestShutdown ?? throw new ArgumentNullException(nameof(requestShutdown));
    }

    public bool Initialize()
    {
        var (loadedSettings, settingsRecovered, _) = _settingsStore.Load();
        _settings = loadedSettings;
        _settings.Clamp();
        _enableTypingStats = _settings.EnableTypingStats;

        LocalizationManager.ApplyLanguage(_settings.UiLanguage);
        ThemeManager.ApplySkin(_settings.SkinId);

        if (_startupService.IsEnabled() != _settings.StartWithWindows)
        {
            _startupService.SetEnabled(_settings.StartWithWindows);
        }

        var dictPath = ResolveDictionaryPath();
        if (dictPath is null)
        {
            System.Windows.MessageBox.Show(
                LocalizationManager.Get("Str_Msg_MissingDictBody"),
                LocalizationManager.Get("Str_Msg_MissingDictTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        var userDbPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PinyinIme",
            "user_data.db");

        try
        {
            _dictionary = new DictionaryRepository(dictPath);
            _userLexicon = new UserLexiconStore(userDbPath);
            _snippetStore = new JsonSnippetStore(JsonSnippetStore.DefaultFilePath);
            _typingStats = new JsonTypingStatsStore(JsonTypingStatsStore.DefaultFilePath);
            _scriptConverter = new ScriptConverter();

            _hanziLookupService = new HanziLookupService(_dictionary, _scriptConverter);
            _onlineTranslator = new OnlineSentenceTranslator();
            _hoverTranslateService = new HoverTranslateService(
                _dispatcher,
                _hanziLookupService,
                () => (_settings.EnableHoverTranslate, _settings.HoverTranslateModifier, _settings.ScriptMode));

            var candidateEngine = new CandidateEngine(_dictionary, _userLexicon, _scriptConverter);
            _inputSession = new InputSession(
                candidateEngine,
                new PunctuationMapper(),
                _settings,
                InputLanguageMode.Chinese,
                _snippetStore,
                GetClipboardTextSafe,
                static () => DateTimeOffset.Now);

            if (_settings.ScriptMode == ChineseScriptMode.Traditional)
            {
                WarmUpTraditionalConverter();
            }

            _learningTask = Task.Run(ConsumeLearningQueueAsync);
            _snippetUseTask = Task.Run(ConsumeSnippetUseQueueAsync);
            _statsTask = Task.Run(ConsumeStatsQueueAsync);

            _candidateWindow = new CandidateWindow();
            var candidateHwnd = new WindowInteropHelper(_candidateWindow).EnsureHandle();
            _candidateWindow.CandidateClicked += OnCandidateClicked;
            _candidateWindow.PageChanged += OnCandidatePageChanged;
            _candidateWindow.AnchorDragged += OnCandidateAnchorDragged;

            _trayIcon = new TrayIconController();
            _trayIcon.ToggleLanguageRequested += OnToggleLanguageRequested;
            _trayIcon.ToggleScriptRequested += OnToggleScriptRequested;
            _trayIcon.ToggleDisplayModeRequested += OnToggleDisplayModeRequested;
            _trayIcon.TogglePunctuationRequested += OnTogglePunctuationRequested;
            _trayIcon.SkinSelected += OnSkinSelectedFromTray;
            _trayIcon.UiLanguageSelected += OnUiLanguageSelectedFromTray;
            _trayIcon.OpenHandwritingRequested += ToggleHandwritingWindow;
            _trayIcon.OpenVoiceRequested += ToggleVoiceWindow;
            _trayIcon.OpenSnippetPaletteRequested += ToggleSnippetPaletteWindow;
            _trayIcon.OpenSettingsRequested += OpenSettingsWindow;
            _trayIcon.RestartAsAdminRequested += RestartAsAdministrator;
            _trayIcon.ExitRequested += _requestShutdown;
            _trayIcon.UpdateState(
                _inputSession.LanguageMode,
                _settings.ScriptMode,
                _settings.DisplayMode,
                _settings.ChinesePunctuation,
                _settings.SkinId,
                _settings.UiLanguage);

            if (settingsRecovered)
            {
                _trayIcon.ShowBalloon(
                    LocalizationManager.Get("Str_Balloon_SettingsRecoveredTitle"),
                    LocalizationManager.Get("Str_Balloon_SettingsRecoveredBody"));
            }

            if (_userLexicon.RecoveredFromCorruption)
            {
                _trayIcon.ShowBalloon(
                    LocalizationManager.Get("Str_Balloon_UserDbRecoveredTitle"),
                    LocalizationManager.Get("Str_Balloon_UserDbRecoveredBody"));
            }

            if (_snippetStore.RecoveredFromCorruption)
            {
                _trayIcon.ShowBalloon(
                    LocalizationManager.Get("Str_Balloon_SnippetsRecoveredTitle"),
                    LocalizationManager.Get("Str_Balloon_SnippetsRecoveredBody"));
            }

            var initialFg = Win32Native.GetForegroundWindow();
            if (IsValidExternalTargetWindow(initialFg))
            {
                Volatile.Write(ref _lastExternalForegroundHwnd, initialFg);
            }

            _focusMonitor.SetExcludedWindowHandle(candidateHwnd);
            _focusMonitor.FocusOrOutsideClickLost += OnFocusOrOutsideClickLost;
            _focusMonitor.ForegroundWindowChanged += OnForegroundWindowChanged;
            _focusMonitor.Start();

            _keyboardHook.KeyIntercepted += OnKeyIntercepted;
            _keyboardHook.Install();

            return true;
        }
        catch (Exception ex)
        {
            Dispose();
            System.Windows.MessageBox.Show(
                LocalizationManager.Format("Str_Msg_StartupErrorBodyFormat", ex.Message),
                LocalizationManager.Get("Str_Msg_StartupErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    public void ShowStartupBalloon()
    {
        _trayIcon?.ShowBalloon(
            LocalizationManager.Get("Str_Balloon_RunningTitle"),
            LocalizationManager.Get("Str_Balloon_RunningBody"));
    }

    public void OpenSettingsWindow()
    {
        if (_disposed || _userLexicon is null || _inputSession is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(OpenSettingsWindow);
            return;
        }

        if (_settingsWindow is null)
        {
            UserSettings settingsSnapshot;
            InputLanguageMode langSnapshot;
            lock (_sessionLock)
            {
                settingsSnapshot = _settings.Clone();
                langSnapshot = _inputSession.LanguageMode;
            }

            _settingsViewModel = new SettingsViewModel(
                settingsSnapshot,
                langSnapshot,
                _userLexicon,
                _snippetStore,
                _scriptConverter,
                _typingStats);
            _settingsViewModel.SettingsChanged += OnSettingsChangedFromWindow;
            _settingsViewModel.OpenHandwritingRequested += ToggleHandwritingWindow;
            _settingsViewModel.OpenVoiceRequested += ToggleVoiceWindow;
            _settingsViewModel.OpenSnippetPaletteRequested += ToggleSnippetPaletteWindow;
            _settingsViewModel.RestartAsAdminRequested += RestartAsAdministrator;
            _settingsViewModel.ResetAnchorRequested += OnResetAnchorRequested;
            _settingsViewModel.ToggleLanguageRequested += OnToggleLanguageRequested;
            _settingsViewModel.CustomDict.LexiconChanged += OnLexiconChanged;
            if (_settingsViewModel.Snippets is not null)
            {
                _settingsViewModel.Snippets.SnippetsChanged += OnSnippetsChanged;
            }

            _settingsWindow = new SettingsWindow(_settingsViewModel);
        }
        else
        {
            UserSettings settingsSnapshot;
            InputLanguageMode langSnapshot;
            lock (_sessionLock)
            {
                settingsSnapshot = _settings.Clone();
                langSnapshot = _inputSession.LanguageMode;
            }

            _settingsViewModel?.SyncFromState(settingsSnapshot, langSnapshot);
            _settingsViewModel?.Snippets?.ReloadSnippets(preserveFormEdits: true);
        }

        if (!_settingsWindow.IsVisible)
        {
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        _settingsWindow.Activate();
        _settingsWindow.Topmost = true;
        _settingsWindow.Topmost = false;
        _settingsWindow.Focus();
    }

    public void ToggleHandwritingWindow()
    {
        if (_disposed || _dictionary is null || _scriptConverter is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(ToggleHandwritingWindow);
            return;
        }

        if (_handwritingWindow is not null && _handwritingWindow.IsVisible)
        {
            _handwritingWindow.Hide();
            return;
        }

        if (_handwritingRecognizer is null)
        {
            var hwPath = ResolveDataFilePath("handwriting_strokes.bin");
            if (hwPath is null)
            {
                _trayIcon?.ShowBalloon(
                    LocalizationManager.Get("Str_Balloon_MissingHandwritingTitle"),
                    LocalizationManager.Get("Str_Balloon_MissingHandwritingBody"));
                return;
            }

            _handwritingRecognizer = new HandwritingRecognizer(hwPath);
        }

        if (_handwritingWindow is null)
        {
            _handwritingWindow = new HandwritingWindow(RecognizeHandwritingStrokes);
            _handwritingWindow.CharacterSelected += ch =>
            {
                CommitTextToTarget(ch);
                var hanzi = JsonTypingStatsStore.CountHanziChars(ch);
                var now = DateTimeOffset.Now;
                EnqueueStat(store => store.RecordHandwritingCommit(hanzi, now));
            };
        }

        _handwritingWindow.SyncPenColor();
        _handwritingWindow.Show();
    }

    private IReadOnlyList<HandwritingMatch> RecognizeHandwritingStrokes(
        IReadOnlyList<IReadOnlyList<StrokePoint>> strokes)
    {
        if (_handwritingRecognizer is null)
        {
            return Array.Empty<HandwritingMatch>();
        }

        ChineseScriptMode scriptMode;
        lock (_sessionLock)
        {
            scriptMode = _settings.ScriptMode;
        }

        return _handwritingRecognizer.Recognize(strokes, _dictionary, _scriptConverter, scriptMode, maxResults: 12);
    }

    public void ToggleVoiceWindow()
    {
        if (_disposed || _scriptConverter is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(ToggleVoiceWindow);
            return;
        }

        if (_voiceWindow is not null && _voiceWindow.IsVisible)
        {
            _voiceWindow.Hide();
            return;
        }

        _voiceService ??= new VoiceRecognitionService(_scriptConverter);

        if (_voiceWindow is null)
        {
            VoiceModelSize initialModel;
            bool initialAutoCommit;
            lock (_sessionLock)
            {
                initialModel = _settings.VoiceModel;
                initialAutoCommit = _settings.VoiceAutoCommit;
            }

            _voiceWindow = new VoiceWindow(
                _voiceService,
                () =>
                {
                    lock (_sessionLock) return _settings.ScriptMode;
                },
                initialModel,
                initialAutoCommit);

            _voiceWindow.TextRecognizedForInsert += text =>
            {
                CommitTextToTarget(text);
                var hanzi = JsonTypingStatsStore.CountHanziChars(text);
                var now = DateTimeOffset.Now;
                EnqueueStat(store => store.RecordVoiceCommit(hanzi, now));
            };
            _voiceWindow.VoiceSettingsChanged += (model, autoCommit) =>
            {
                UserSettings snapshot;
                lock (_sessionLock)
                {
                    _settings.VoiceModel = model;
                    _settings.VoiceAutoCommit = autoCommit;
                    snapshot = _settings.Clone();
                }

                SaveSettingsSafe(snapshot);
            };
        }

        _voiceWindow.RefreshDevices();
        _voiceWindow.Show();
    }

    private async void OpenQuickTranslateFromSelectionAsync()
    {
        if (_disposed || _hanziLookupService is null || _onlineTranslator is null)
        {
            return;
        }

        string? previousClipboard = null;
        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                previousClipboard = System.Windows.Clipboard.GetText();
            }

            System.Windows.Clipboard.Clear();
        }
        catch
        {
            // Ignore clipboard lock errors.
        }

        SendCtrlC();
        await Task.Delay(110);

        if (_disposed)
        {
            return;
        }

        string? captured = null;
        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                captured = System.Windows.Clipboard.GetText()?.Trim();
            }
        }
        catch
        {
            // Ignore clipboard lock errors.
        }

        if (!string.IsNullOrWhiteSpace(previousClipboard)
            && !string.Equals(previousClipboard, captured, StringComparison.Ordinal))
        {
            try
            {
                System.Windows.Clipboard.SetText(previousClipboard);
            }
            catch
            {
                // Ignore clipboard restore errors.
            }
        }

        var textToTranslate = !string.IsNullOrWhiteSpace(captured) ? captured : previousClipboard;

        if (_quickTranslateWindow is null)
        {
            _quickTranslateWindow = new QuickTranslateWindow(
                _hanziLookupService,
                _onlineTranslator,
                () => _settings.ScriptMode);
            var hwnd = new WindowInteropHelper(_quickTranslateWindow).EnsureHandle();
            Volatile.Write(ref _quickTranslateHwnd, hwnd);
        }

        _quickTranslateWindow.OpenWithText(textToTranslate);
    }

    private static void SendCtrlC()
    {
        const ushort vkC = 0x43;
        var inputs = new Win32Native.INPUT[]
        {
            // Release Shift in case user is still holding Ctrl+Shift+T
            new()
            {
                type = Win32Native.INPUT_KEYBOARD,
                U = new Win32Native.InputUnion
                {
                    ki = new Win32Native.KEYBDINPUT { wVk = Win32Native.VK_SHIFT, dwFlags = Win32Native.KEYEVENTF_KEYUP }
                }
            },
            new()
            {
                type = Win32Native.INPUT_KEYBOARD,
                U = new Win32Native.InputUnion
                {
                    ki = new Win32Native.KEYBDINPUT { wVk = Win32Native.VK_CONTROL }
                }
            },
            new()
            {
                type = Win32Native.INPUT_KEYBOARD,
                U = new Win32Native.InputUnion
                {
                    ki = new Win32Native.KEYBDINPUT { wVk = vkC }
                }
            },
            new()
            {
                type = Win32Native.INPUT_KEYBOARD,
                U = new Win32Native.InputUnion
                {
                    ki = new Win32Native.KEYBDINPUT { wVk = vkC, dwFlags = Win32Native.KEYEVENTF_KEYUP }
                }
            },
            new()
            {
                type = Win32Native.INPUT_KEYBOARD,
                U = new Win32Native.InputUnion
                {
                    ki = new Win32Native.KEYBDINPUT { wVk = Win32Native.VK_CONTROL, dwFlags = Win32Native.KEYEVENTF_KEYUP }
                }
            }
        };

        _ = Win32Native.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<Win32Native.INPUT>());
    }

    public void ToggleSnippetPaletteWindow()
        => ToggleSnippetPaletteWindowInternal(IntPtr.Zero);

    private void ToggleSnippetPaletteWindowInternal(IntPtr capturedForegroundHwnd)
    {
        if (_disposed || _snippetStore is null || _scriptConverter is null || _inputSession is null)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => ToggleSnippetPaletteWindowInternal(capturedForegroundHwnd));
            return;
        }

        if (_snippetPaletteWindow is not null && _snippetPaletteWindow.IsVisible)
        {
            DismissSnippetPalette(restoreTargetFocus: true);
            return;
        }

        Interlocked.Increment(ref _paletteCommitSeq);
        _paletteTargetHwnd = ResolvePaletteTargetHwnd(capturedForegroundHwnd);

        ChineseScriptMode scriptMode;
        lock (_sessionLock)
        {
            // Always cancel composition unconditionally so _shiftTapEligible is reset before
            // the palette takes foreground focus.
            _inputSession.CancelComposition();
            scriptMode = _settings.ScriptMode;
        }

        Interlocked.Increment(ref _popupRenderSeq);
        _candidateWindow?.HidePopup();

        if (_snippetPaletteWindow is null)
        {
            _snippetPaletteWindow = new SnippetPaletteWindow(
                _snippetStore,
                _scriptConverter,
                GetClipboardTextSafe);
            var hwnd = new WindowInteropHelper(_snippetPaletteWindow).EnsureHandle();
            Volatile.Write(ref _snippetPaletteHwnd, hwnd);
            _snippetPaletteWindow.SnippetCommitted += OnSnippetCommittedFromPalette;
            _snippetPaletteWindow.DismissRequested += OnSnippetPaletteDismissRequested;
        }

        _snippetPaletteWindow.OpenAndFocus(scriptMode, _paletteTargetHwnd);
    }

    private void OnSnippetPaletteDismissRequested()
    {
        if (_disposed)
        {
            return;
        }

        DismissSnippetPalette(restoreTargetFocus: true);
    }

    private void DismissSnippetPalette(bool restoreTargetFocus)
    {
        Interlocked.Increment(ref _paletteCommitSeq);

        if (restoreTargetFocus)
        {
            var targetHwnd = _paletteTargetHwnd;
            if (targetHwnd != IntPtr.Zero && Win32Native.IsWindow(targetHwnd))
            {
                // Restore target window focus while SnippetPaletteWindow is still foreground
                // so Windows allows SetForegroundWindow reliably.
                Win32Native.SetForegroundWindow(targetHwnd);
            }
        }

        _snippetPaletteWindow?.Hide();
    }

    private void OnSnippetCommittedFromPalette(SnippetEntry entry, ExpandedSnippet expanded)
    {
        if (_disposed)
        {
            return;
        }

        var commitSeq = Interlocked.Increment(ref _paletteCommitSeq);
        var targetHwnd = _paletteTargetHwnd;
        var focusRequested = false;

        if (targetHwnd != IntPtr.Zero && Win32Native.IsWindow(targetHwnd))
        {
            // Restore target window focus BEFORE hiding the palette while our process
            // still owns foreground rights.
            focusRequested = Win32Native.SetForegroundWindow(targetHwnd);
        }

        _snippetPaletteWindow?.Hide();
        _ = CompleteSnippetCommitAfterFocusAsync(targetHwnd, entry.Id, entry.Trigger.Length + 1, expanded, commitSeq, focusRequested);
    }

    private async Task CompleteSnippetCommitAfterFocusAsync(
        IntPtr targetHwnd,
        string snippetId,
        int triggerChars,
        ExpandedSnippet expanded,
        long commitSeq,
        bool focusRequested)
    {
        try
        {
            if (targetHwnd == IntPtr.Zero || !Win32Native.IsWindow(targetHwnd))
            {
                return;
            }

            await Task.Delay(45).ConfigureAwait(false);

            if (_disposed
                || commitSeq != Volatile.Read(ref _paletteCommitSeq)
                || !Win32Native.IsWindow(targetHwnd))
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                var paletteHwnd = Volatile.Read(ref _snippetPaletteHwnd);
                if (_disposed
                    || commitSeq != Volatile.Read(ref _paletteCommitSeq)
                    || !Win32Native.IsWindow(targetHwnd))
                {
                    return;
                }

                var currentFg = Win32Native.GetForegroundWindow();
                if (currentFg == IntPtr.Zero || currentFg == paletteHwnd)
                {
                    return;
                }

                if (Win32Native.GetWindowThreadProcessId(targetHwnd, out var targetPid) == 0)
                {
                    return;
                }

                if (targetPid != _currentProcessId)
                {
                    if (Win32Native.GetWindowThreadProcessId(currentFg, out var currentFgPid) == 0
                        || currentFgPid == _currentProcessId
                        || (!focusRequested && currentFg != targetHwnd))
                    {
                        return;
                    }
                }
                else if (currentFg != targetHwnd)
                {
                    return;
                }

                CommitTextToTarget(expanded.Text, expanded.CursorLeftSteps);
                EnqueueSnippetUse(snippetId);
                var expandedLen = expanded.Text.Length;
                var now = DateTimeOffset.Now;
                EnqueueStat(store => store.RecordSnippetCommit(expandedLen, triggerChars, now));
            }, DispatcherPriority.Send);
        }
        catch
        {
            // Never allow unhandled async exceptions during focus restoration.
        }
    }

    private void OnForegroundWindowChanged(IntPtr hwnd)
    {
        if (IsValidExternalTargetWindow(hwnd))
        {
            Volatile.Write(ref _lastExternalForegroundHwnd, hwnd);
        }
    }

    private IntPtr ResolvePaletteTargetHwnd(IntPtr preferredForegroundHwnd)
    {
        if (preferredForegroundHwnd != IntPtr.Zero
            && _settingsWindow is { IsVisible: true }
            && _settingsViewModel?.IsSandboxTab == true
            && Win32Native.IsWindow(preferredForegroundHwnd)
            && new WindowInteropHelper(_settingsWindow).Handle == preferredForegroundHwnd)
        {
            return preferredForegroundHwnd;
        }

        if (IsValidExternalTargetWindow(preferredForegroundHwnd))
        {
            return preferredForegroundHwnd;
        }

        var currentFg = Win32Native.GetForegroundWindow();
        if (IsValidExternalTargetWindow(currentFg))
        {
            return currentFg;
        }

        var lastExternal = Volatile.Read(ref _lastExternalForegroundHwnd);
        if (IsValidExternalTargetWindow(lastExternal))
        {
            return lastExternal;
        }

        return IntPtr.Zero;
    }

    private bool IsValidExternalTargetWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32Native.IsWindow(hwnd))
        {
            return false;
        }

        if (Win32Native.GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid == _currentProcessId)
        {
            return false;
        }

        var className = Win32Native.GetWindowClassName(hwnd);
        if (string.Equals(className, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(className, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(className, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase)
            || string.Equals(className, "TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase)
            || string.Equals(className, "#32768", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private string GetClipboardTextSafe()
        => Win32Native.ReadClipboardUnicodeTextNonBlocking(SnippetExpander.MaxClipboardLength * 2 + 64);

    private bool OnKeyIntercepted(ImeKeyEvent keyEvent)
    {
        if (_disposed || _inputSession is null)
        {
            return false;
        }

        if (keyEvent.IsKeyDown && keyEvent.CtrlPressed && keyEvent.ShiftPressed && !keyEvent.AltPressed && !keyEvent.WinPressed && keyEvent.Key == ImeKey.H)
        {
            _dispatcher.BeginInvoke(ToggleHandwritingWindow);
            return true;
        }

        if (keyEvent.IsKeyDown && keyEvent.CtrlPressed && keyEvent.ShiftPressed && !keyEvent.AltPressed && !keyEvent.WinPressed && keyEvent.Key == ImeKey.V)
        {
            _dispatcher.BeginInvoke(ToggleVoiceWindow);
            return true;
        }

        if (keyEvent.IsKeyDown && keyEvent.CtrlPressed && keyEvent.ShiftPressed && !keyEvent.AltPressed && !keyEvent.WinPressed && keyEvent.Key == ImeKey.P)
        {
            var capturedFg = Win32Native.GetForegroundWindow();
            _dispatcher.BeginInvoke(() => ToggleSnippetPaletteWindowInternal(capturedFg));
            return true;
        }

        if (keyEvent.IsKeyDown && keyEvent.CtrlPressed && keyEvent.ShiftPressed && !keyEvent.AltPressed && !keyEvent.WinPressed && keyEvent.Key == ImeKey.T)
        {
            _dispatcher.BeginInvoke(OpenQuickTranslateFromSelectionAsync);
            return true;
        }

        var currentFg = Win32Native.GetForegroundWindow();
        var paletteHwnd = Volatile.Read(ref _snippetPaletteHwnd);
        var quickTranslateHwnd = Volatile.Read(ref _quickTranslateHwnd);
        if ((paletteHwnd != IntPtr.Zero && currentFg == paletteHwnd)
            || (quickTranslateHwnd != IntPtr.Zero && currentFg == quickTranslateHwnd))
        {
            if (keyEvent.Key == ImeKey.Shift && !keyEvent.IsKeyDown)
            {
                lock (_sessionLock)
                {
                    _inputSession.HandleKey(keyEvent);
                }
            }

            return false;
        }

        InputResult result;
        UserSettings settingsSnapshot;

        lock (_sessionLock)
        {
            result = _inputSession.HandleKey(keyEvent);
            if (result.StateFlagsChanged)
            {
                _settings.ScriptMode = result.ScriptMode;
                _settings.DisplayMode = result.DisplayMode;
                _settings.ChinesePunctuation = result.ChinesePunctuation;
            }

            settingsSnapshot = _settings.Clone();
        }

        EnqueueLearnedItems(result.LearnedItems);
        EnqueueSnippetUse(result.UsedSnippetId);
        RecordInputResultStats(result);

        if (!string.IsNullOrEmpty(result.CommitText) || result.CursorLeftSteps > 0)
        {
            var textToCommit = result.CommitText ?? string.Empty;
            var cursorLeftSteps = result.CursorLeftSteps;
            _dispatcher.BeginInvoke(DispatcherPriority.Send, () => CommitTextToTarget(textToCommit, cursorLeftSteps));
        }

        SchedulePopupUpdate(result, settingsSnapshot);

        if (result.StateFlagsChanged)
        {
            var lang = result.LanguageMode;
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, () => HandleStateFlagsChangedOnUi(settingsSnapshot, lang));
        }

        return result.Handled;
    }

    private void CommitTextToTarget(string text, int cursorLeftSteps = 0)
    {
        if (_disposed || (string.IsNullOrEmpty(text) && cursorLeftSteps <= 0))
        {
            return;
        }

        var sent = _textInjector.SendText(text, cursorLeftSteps);
        if (!sent && !_uipiHintShown && !AdminElevationHelper.IsRunningAsAdministrator())
        {
            _uipiHintShown = true;
            _trayIcon?.ShowBalloon(
                LocalizationManager.Get("Str_Balloon_UipiBlockedTitle"),
                LocalizationManager.Get("Str_Balloon_UipiBlockedBody"));
        }
    }

    private void SchedulePopupUpdate(InputResult result, UserSettings settingsSnapshot)
    {
        var seq = Interlocked.Increment(ref _popupRenderSeq);
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (_disposed || _candidateWindow is null || seq != Volatile.Read(ref _popupRenderSeq))
            {
                return;
            }

            if (result.ShowPopup)
            {
                _candidateWindow.ViewModel.UpdateFromResult(result, settingsSnapshot);

                PointDip? manualAnchor = settingsSnapshot.ManualAnchorX.HasValue && settingsSnapshot.ManualAnchorY.HasValue
                    ? new PointDip(settingsSnapshot.ManualAnchorX.Value, settingsSnapshot.ManualAnchorY.Value)
                    : null;

                var (caretDip, workAreaDip) = _caretLocator.GetCaretScreenDip(manualAnchor);
                _candidateWindow.ShowAt(caretDip, workAreaDip);
            }
            else
            {
                _candidateWindow.HidePopup();
            }
        });
    }

    private void HandleStateFlagsChangedOnUi(UserSettings settingsSnapshot, InputLanguageMode lang)
    {
        if (_disposed)
        {
            return;
        }

        if (settingsSnapshot.ScriptMode == ChineseScriptMode.Traditional)
        {
            WarmUpTraditionalConverter();
        }

        _trayIcon?.UpdateState(
            lang,
            settingsSnapshot.ScriptMode,
            settingsSnapshot.DisplayMode,
            settingsSnapshot.ChinesePunctuation);

        _settingsViewModel?.SyncFromState(settingsSnapshot, lang);
        SaveSettingsSafe(settingsSnapshot);
    }

    private void OnCandidateClicked(int indexOnPage)
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputResult result;
        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            result = _inputSession.SelectCandidateOnPage(indexOnPage);
            settingsSnapshot = _settings.Clone();
        }

        ApplyResultFromUi(result, settingsSnapshot);
    }

    private void OnCandidatePageChanged(int delta)
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputResult result;
        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            result = delta > 0 ? _inputSession.NextPage() : _inputSession.PreviousPage();
            settingsSnapshot = _settings.Clone();
        }

        ApplyResultFromUi(result, settingsSnapshot);
    }

    private void OnCandidateAnchorDragged(double leftDip, double topDip)
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            _settings.ManualAnchorX = leftDip;
            _settings.ManualAnchorY = topDip;
            _inputSession.UpdateSettings(_settings);
            settingsSnapshot = _settings.Clone();
        }

        SaveSettingsSafe(settingsSnapshot);
    }

    private void OnFocusOrOutsideClickLost()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        bool wasComposing;
        lock (_sessionLock)
        {
            wasComposing = _inputSession.IsComposing;
            if (wasComposing)
            {
                _inputSession.CancelComposition();
            }
        }

        if (wasComposing)
        {
            Interlocked.Increment(ref _popupRenderSeq);
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _candidateWindow?.HidePopup());
        }
    }

    private void OnToggleLanguageRequested()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputResult result;
        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            result = _inputSession.ToggleLanguageMode();
            settingsSnapshot = _settings.Clone();
        }

        ApplyResultFromUi(result, settingsSnapshot);
    }

    private void OnToggleScriptRequested()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputResult result;
        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            result = _inputSession.ToggleScriptMode();
            _settings.ScriptMode = result.ScriptMode;
            settingsSnapshot = _settings.Clone();
        }

        ApplyResultFromUi(result, settingsSnapshot);
    }

    private void OnToggleDisplayModeRequested()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputResult result;
        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            result = _inputSession.ToggleDisplayMode();
            _settings.DisplayMode = result.DisplayMode;
            settingsSnapshot = _settings.Clone();
        }

        ApplyResultFromUi(result, settingsSnapshot);
    }

    private void OnTogglePunctuationRequested()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputResult result;
        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            result = _inputSession.ToggleChinesePunctuation();
            _settings.ChinesePunctuation = result.ChinesePunctuation;
            settingsSnapshot = _settings.Clone();
        }

        ApplyResultFromUi(result, settingsSnapshot);
    }

    private void OnSkinSelectedFromTray(string skinId)
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        var normalized = SkinCatalog.NormalizeSkinId(skinId);
        InputLanguageMode lang;
        UserSettings settingsSnapshot;

        lock (_sessionLock)
        {
            _settings.SkinId = normalized;
            _settings.Theme = normalized switch
            {
                SkinCatalog.FluentLightId => ThemePreference.Light,
                SkinCatalog.FluentDarkId => ThemePreference.Dark,
                SkinCatalog.SystemSkinId => ThemePreference.System,
                _ => SkinCatalog.TryGetExplicitSkin(normalized)?.IsDark == true
                    ? ThemePreference.Dark
                    : ThemePreference.Light
            };

            var explicitSkin = SkinCatalog.TryGetExplicitSkin(normalized);
            if (explicitSkin is not null)
            {
                _settings.PopupOpacity = explicitSkin.DefaultOpacity;
                _settings.PopupCornerRadius = explicitSkin.DefaultCornerRadius;
            }

            _settings.Clamp();
            _inputSession.UpdateSettings(_settings);
            lang = _inputSession.LanguageMode;
            settingsSnapshot = _settings.Clone();
        }

        ThemeManager.ApplySkin(settingsSnapshot.SkinId);
        _handwritingWindow?.SyncPenColor();

        _trayIcon?.UpdateState(
            lang,
            settingsSnapshot.ScriptMode,
            settingsSnapshot.DisplayMode,
            settingsSnapshot.ChinesePunctuation,
            settingsSnapshot.SkinId);

        _settingsViewModel?.SyncFromState(settingsSnapshot, lang);
        SaveSettingsSafe(settingsSnapshot);
    }

    private void OnUiLanguageSelectedFromTray(UiLanguage language)
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputLanguageMode lang;
        UserSettings settingsSnapshot;

        lock (_sessionLock)
        {
            if (_settings.UiLanguage == language)
            {
                return;
            }

            _settings.UiLanguage = language;
            _settings.Clamp();
            _inputSession.UpdateSettings(_settings);
            lang = _inputSession.LanguageMode;
            settingsSnapshot = _settings.Clone();
        }

        LocalizationManager.ApplyLanguage(settingsSnapshot.UiLanguage);
        _trayIcon?.RefreshLocalizedTexts();
        _trayIcon?.UpdateState(
            lang,
            settingsSnapshot.ScriptMode,
            settingsSnapshot.DisplayMode,
            settingsSnapshot.ChinesePunctuation,
            settingsSnapshot.SkinId,
            settingsSnapshot.UiLanguage);

        _settingsViewModel?.SyncFromState(settingsSnapshot, lang);
        SaveSettingsSafe(settingsSnapshot);
    }

    private void OnSettingsChangedFromWindow(UserSettings updated)
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        InputLanguageMode lang;
        UserSettings settingsSnapshot;
        bool skinChanged;
        bool startupChanged;
        bool uiLanguageChanged;

        lock (_sessionLock)
        {
            skinChanged = !string.Equals(_settings.SkinId, updated.SkinId, StringComparison.OrdinalIgnoreCase)
                          || _settings.Theme != updated.Theme;
            startupChanged = _settings.StartWithWindows != updated.StartWithWindows;
            uiLanguageChanged = _settings.UiLanguage != updated.UiLanguage;

            // Preserve manual anchor coordinates managed by CandidateWindow dragging.
            updated.ManualAnchorX = _settings.ManualAnchorX;
            updated.ManualAnchorY = _settings.ManualAnchorY;
            updated.Clamp();

            _settings = updated.Clone();
            _enableTypingStats = _settings.EnableTypingStats;
            _inputSession.UpdateSettings(_settings);
            lang = _inputSession.LanguageMode;
            settingsSnapshot = _settings.Clone();
        }

        if (uiLanguageChanged)
        {
            LocalizationManager.ApplyLanguage(settingsSnapshot.UiLanguage);
            _trayIcon?.RefreshLocalizedTexts();
        }

        if (skinChanged)
        {
            ThemeManager.ApplySkin(settingsSnapshot.SkinId);
            _handwritingWindow?.SyncPenColor();
        }

        if (startupChanged)
        {
            _startupService.SetEnabled(settingsSnapshot.StartWithWindows);
        }

        if (settingsSnapshot.ScriptMode == ChineseScriptMode.Traditional)
        {
            WarmUpTraditionalConverter();
        }

        _trayIcon?.UpdateState(
            lang,
            settingsSnapshot.ScriptMode,
            settingsSnapshot.DisplayMode,
            settingsSnapshot.ChinesePunctuation,
            settingsSnapshot.SkinId,
            settingsSnapshot.UiLanguage);

        SaveSettingsSafe(settingsSnapshot);
    }

    private void OnResetAnchorRequested()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        UserSettings settingsSnapshot;
        lock (_sessionLock)
        {
            _settings.ManualAnchorX = null;
            _settings.ManualAnchorY = null;
            _inputSession.UpdateSettings(_settings);
            settingsSnapshot = _settings.Clone();
        }

        SaveSettingsSafe(settingsSnapshot);
        _trayIcon?.ShowBalloon(
            LocalizationManager.Get("Str_Balloon_AnchorResetTitle"),
            LocalizationManager.Get("Str_Balloon_AnchorResetBody"));
    }

    private void OnLexiconChanged()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        lock (_sessionLock)
        {
            if (_inputSession.IsComposing)
            {
                _inputSession.UpdateSettings(_settings);
            }
        }
    }

    private void OnSnippetsChanged()
    {
        if (_disposed || _inputSession is null)
        {
            return;
        }

        ChineseScriptMode scriptMode;
        lock (_sessionLock)
        {
            scriptMode = _settings.ScriptMode;
            if (_inputSession.IsComposing)
            {
                _inputSession.UpdateSettings(_settings);
            }
        }

        if (_snippetPaletteWindow is not null && _snippetPaletteWindow.IsVisible)
        {
            _snippetPaletteWindow.ViewModel.Refresh(scriptMode, clearQuery: false);
        }
    }

    private void ApplyResultFromUi(InputResult result, UserSettings settingsSnapshot)
    {
        EnqueueLearnedItems(result.LearnedItems);
        EnqueueSnippetUse(result.UsedSnippetId);
        RecordInputResultStats(result);

        if (!string.IsNullOrEmpty(result.CommitText) || result.CursorLeftSteps > 0)
        {
            CommitTextToTarget(result.CommitText ?? string.Empty, result.CursorLeftSteps);
        }

        SchedulePopupUpdate(result, settingsSnapshot);

        if (result.StateFlagsChanged)
        {
            HandleStateFlagsChangedOnUi(settingsSnapshot, result.LanguageMode);
        }
    }

    private void RestartAsAdministrator()
    {
        if (_disposed || AdminElevationHelper.IsRunningAsAdministrator())
        {
            return;
        }

        _keyboardHook.Uninstall();
        _focusMonitor.Stop();
        _releaseSingleInstanceForElevation();

        var started = AdminElevationHelper.RestartAsAdministrator();
        if (started)
        {
            _requestShutdown();
            return;
        }

        // User canceled UAC prompt: restore single-instance guard and hooks cleanly.
        _reacquireSingleInstanceAfterCancel();
        _focusMonitor.Start();
        _keyboardHook.Install();
    }

    private void EnqueueLearnedItems(IReadOnlyList<(string Phrase, string PinyinPlain)>? items)
    {
        if (items is null || items.Count == 0)
        {
            return;
        }

        for (var i = 0; i < items.Count; i++)
        {
            _learningChannel.Writer.TryWrite(items[i]);
        }
    }

    private void EnqueueSnippetUse(string? snippetId)
    {
        if (!string.IsNullOrWhiteSpace(snippetId))
        {
            _snippetUseChannel.Writer.TryWrite(snippetId);
        }
    }

    private async Task ConsumeSnippetUseQueueAsync()
    {
        try
        {
            await foreach (var snippetId in _snippetUseChannel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if (_snippetStore is not null)
                    {
                        _snippetStore.RecordUse(snippetId);
                        if (!_disposed)
                        {
                            _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                            {
                                if (!_disposed && _settingsWindow is { IsVisible: true })
                                {
                                    _settingsViewModel?.Snippets?.ReloadSnippets(preserveFormEdits: true);
                                }
                            });
                        }
                    }
                }
                catch
                {
                    // Never crash background snippet usage consumer on transient I/O errors.
                }
            }
        }
        catch
        {
            // Channel completed or canceled during shutdown.
        }
    }

    private void EnqueueStat(Action<ITypingStatsStore> action)
    {
        if (_disposed || !_enableTypingStats)
        {
            return;
        }

        _statsChannel.Writer.TryWrite(action);
    }

    private void RecordInputResultStats(InputResult result)
    {
        if (string.IsNullOrEmpty(result.CommitText))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (!string.IsNullOrEmpty(result.UsedSnippetId))
        {
            var expandedLen = result.CommitText.Length;
            EnqueueStat(store => store.RecordSnippetCommit(expandedLen, triggerChars: 3, now));
            return;
        }

        var hanzi = JsonTypingStatsStore.CountHanziChars(result.CommitText);
        if (hanzi > 0)
        {
            var isFirstCandidate = result.CommittedFirstCandidate;
            EnqueueStat(store => store.RecordPinyinCommit(hanzi, keystrokes: hanzi * 2, isFirstCandidate, now));
        }
    }

    private async Task ConsumeStatsQueueAsync()
    {
        try
        {
            await foreach (var action in _statsChannel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if (_typingStats is not null)
                    {
                        action(_typingStats);
                    }
                }
                catch
                {
                    // Never crash background stats consumer on transient I/O errors.
                }
            }
        }
        catch
        {
            // Channel completed or canceled during shutdown.
        }
    }

    private async Task ConsumeLearningQueueAsync()
    {
        try
        {
            await foreach (var (phrase, pinyinPlain) in _learningChannel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    _userLexicon?.RecordUsage(phrase, pinyinPlain);
                }
                catch
                {
                    // Never crash background learning consumer on transient I/O errors.
                }
            }
        }
        catch
        {
            // Channel completed or canceled during shutdown.
        }
    }

    private void WarmUpTraditionalConverter()
    {
        if (_traditionalWarmupStarted || _scriptConverter is null)
        {
            return;
        }

        _traditionalWarmupStarted = true;
        var converter = _scriptConverter;
        _ = Task.Run(() =>
        {
            try
            {
                converter.Convert("汉", ChineseScriptMode.Traditional);
            }
            catch
            {
                // Ignore warm-up errors; real conversion will handle fallback.
            }
        });
    }

    private void SaveSettingsSafe(UserSettings settings)
    {
        try
        {
            _settingsStore.Save(settings);
        }
        catch
        {
            // Best-effort settings save.
        }
    }

    private static string? ResolveDictionaryPath() => ResolveDataFilePath("pinyin_dict.db");

    private static string? ResolveDataFilePath(string fileName)
    {
        var localPath = Path.Combine(AppContext.BaseDirectory, "data", fileName);
        if (File.Exists(localPath))
        {
            return localPath;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "data", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _keyboardHook.KeyIntercepted -= OnKeyIntercepted;
        _keyboardHook.Dispose();

        _focusMonitor.FocusOrOutsideClickLost -= OnFocusOrOutsideClickLost;
        _focusMonitor.ForegroundWindowChanged -= OnForegroundWindowChanged;
        _focusMonitor.Dispose();

        _hoverTranslateService?.Dispose();
        _hoverTranslateService = null;

        _learningChannel.Writer.TryComplete();
        _snippetUseChannel.Writer.TryComplete();
        _statsChannel.Writer.TryComplete();
        try
        {
            var shutdownTasks = new List<Task>(3);
            if (_learningTask is not null)
            {
                shutdownTasks.Add(_learningTask);
            }

            if (_snippetUseTask is not null)
            {
                shutdownTasks.Add(_snippetUseTask);
            }

            if (_statsTask is not null)
            {
                shutdownTasks.Add(_statsTask);
            }

            if (shutdownTasks.Count > 0)
            {
                Task.WhenAll(shutdownTasks).Wait(TimeSpan.FromMilliseconds(1500));
            }
        }
        catch
        {
            // Ignore shutdown wait timeouts.
        }

        if (_snippetPaletteWindow is not null)
        {
            _snippetPaletteWindow.SnippetCommitted -= OnSnippetCommittedFromPalette;
            _snippetPaletteWindow.DismissRequested -= OnSnippetPaletteDismissRequested;
            _snippetPaletteWindow.AllowClose = true;
            _snippetPaletteWindow.Close();
            _snippetPaletteWindow = null;
        }

        Volatile.Write(ref _snippetPaletteHwnd, IntPtr.Zero);

        if (_settingsViewModel is not null)
        {
            _settingsViewModel.SettingsChanged -= OnSettingsChangedFromWindow;
            _settingsViewModel.OpenHandwritingRequested -= ToggleHandwritingWindow;
            _settingsViewModel.OpenVoiceRequested -= ToggleVoiceWindow;
            _settingsViewModel.OpenSnippetPaletteRequested -= ToggleSnippetPaletteWindow;
            _settingsViewModel.RestartAsAdminRequested -= RestartAsAdministrator;
            _settingsViewModel.ResetAnchorRequested -= OnResetAnchorRequested;
            _settingsViewModel.ToggleLanguageRequested -= OnToggleLanguageRequested;
            _settingsViewModel.CustomDict.LexiconChanged -= OnLexiconChanged;
            if (_settingsViewModel.Snippets is not null)
            {
                _settingsViewModel.Snippets.SnippetsChanged -= OnSnippetsChanged;
            }
            _settingsViewModel.Dispose();
            _settingsViewModel = null;
        }

        if (_settingsWindow is not null)
        {
            _settingsWindow.AllowClose = true;
            _settingsWindow.Close();
            _settingsWindow = null;
        }

        if (_handwritingWindow is not null)
        {
            _handwritingWindow.Close();
            _handwritingWindow = null;
        }

        if (_voiceWindow is not null)
        {
            _voiceWindow.Close();
            _voiceWindow = null;
        }

        _voiceService?.Dispose();
        _voiceService = null;

        if (_quickTranslateWindow is not null)
        {
            Volatile.Write(ref _quickTranslateHwnd, IntPtr.Zero);
            _quickTranslateWindow.Close();
            _quickTranslateWindow = null;
        }

        if (_candidateWindow is not null)
        {
            _candidateWindow.CandidateClicked -= OnCandidateClicked;
            _candidateWindow.PageChanged -= OnCandidatePageChanged;
            _candidateWindow.AnchorDragged -= OnCandidateAnchorDragged;
            _candidateWindow.Close();
            _candidateWindow = null;
        }

        if (_trayIcon is not null)
        {
            _trayIcon.UiLanguageSelected -= OnUiLanguageSelectedFromTray;
            _trayIcon.OpenSnippetPaletteRequested -= ToggleSnippetPaletteWindow;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _typingStats?.Dispose();
        _typingStats = null;

        _userLexicon?.Dispose();
        _userLexicon = null;

        _dictionary?.Dispose();
        _dictionary = null;
    }
}
