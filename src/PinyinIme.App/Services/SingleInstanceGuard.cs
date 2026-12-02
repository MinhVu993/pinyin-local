namespace PinyinIme.App.Services;

public sealed class SingleInstanceGuard : IDisposable
{
    public const string MutexName = @"Local\PinyinVietIme_SingleInstance";
    public const string ShowSettingsEventName = @"Local\PinyinVietIme_ShowSettings";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _showSettingsEvent;
    private readonly ManualResetEvent? _stopEvent;
    private readonly Thread? _listenerThread;
    private volatile bool _disposed;

    public bool IsPrimaryInstance { get; }

    public event Action? ShowSettingsRequested;

    public SingleInstanceGuard()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsPrimaryInstance = createdNew;

        if (IsPrimaryInstance)
        {
            _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
            _stopEvent = new ManualResetEvent(false);
            _listenerThread = new Thread(ListenLoop)
            {
                IsBackground = true,
                Name = "PinyinIme.SingleInstanceListener"
            };
            _listenerThread.Start();
        }
    }

    public void SignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out var existingEvent))
            {
                using (existingEvent)
                {
                    existingEvent.Set();
                }
            }
        }
        catch
        {
            // Best-effort signaling when existing instance is exiting or inaccessible.
        }
    }

    private void ListenLoop()
    {
        if (_showSettingsEvent is null || _stopEvent is null)
        {
            return;
        }

        WaitHandle[] handles = [_showSettingsEvent, _stopEvent];
        while (!_disposed)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(handles);
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (signaled == 1 || _disposed)
            {
                break;
            }

            if (signaled == 0)
            {
                try
                {
                    ShowSettingsRequested?.Invoke();
                }
                catch
                {
                    // Never crash background listener thread on subscriber exceptions.
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _stopEvent?.Set();
            _listenerThread?.Join(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Ignore shutdown wait errors.
        }

        _showSettingsEvent?.Dispose();
        _stopEvent?.Dispose();

        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if thread affinity differs on shutdown.
            }
        }

        _mutex.Dispose();
    }
}
