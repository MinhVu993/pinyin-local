using System.Windows;
using PinyinIme.App.Services;

namespace PinyinIme.App;

public partial class App : System.Windows.Application
{
    private SingleInstanceGuard? _singleInstanceGuard;
    private ImeCoordinator? _coordinator;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceGuard = new SingleInstanceGuard();
        if (!_singleInstanceGuard.IsPrimaryInstance)
        {
            _singleInstanceGuard.SignalExistingInstance();
            _singleInstanceGuard.Dispose();
            _singleInstanceGuard = null;
            Shutdown(0);
            return;
        }

        _coordinator = new ImeCoordinator(
            Dispatcher,
            releaseSingleInstanceForElevation: ReleaseSingleInstanceForElevation,
            reacquireSingleInstanceAfterCancel: ReacquireSingleInstanceAfterCancel,
            requestShutdown: () => Dispatcher.BeginInvoke(() => Shutdown(0)));

        if (!_coordinator.Initialize())
        {
            _coordinator.Dispose();
            _coordinator = null;
            _singleInstanceGuard.Dispose();
            _singleInstanceGuard = null;
            Shutdown(1);
            return;
        }

        _singleInstanceGuard.ShowSettingsRequested += OnShowSettingsRequested;
        _coordinator.ShowStartupBalloon();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _coordinator?.Dispose();
        _coordinator = null;

        if (_singleInstanceGuard is not null)
        {
            _singleInstanceGuard.ShowSettingsRequested -= OnShowSettingsRequested;
            _singleInstanceGuard.Dispose();
            _singleInstanceGuard = null;
        }

        base.OnExit(e);
    }

    private void OnShowSettingsRequested()
    {
        Dispatcher.BeginInvoke(() => _coordinator?.OpenSettingsWindow());
    }

    private void ReleaseSingleInstanceForElevation()
    {
        if (_singleInstanceGuard is not null)
        {
            _singleInstanceGuard.ShowSettingsRequested -= OnShowSettingsRequested;
            _singleInstanceGuard.Dispose();
            _singleInstanceGuard = null;
        }
    }

    private bool ReacquireSingleInstanceAfterCancel()
    {
        var guard = new SingleInstanceGuard();
        if (guard.IsPrimaryInstance)
        {
            _singleInstanceGuard = guard;
            _singleInstanceGuard.ShowSettingsRequested += OnShowSettingsRequested;
            return true;
        }

        guard.Dispose();
        return false;
    }
}
