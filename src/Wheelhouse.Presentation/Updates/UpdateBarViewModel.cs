using Wheelhouse.Presentation.Mvvm;
using Wheelhouse.Presentation.Services;

namespace Wheelhouse.Presentation.Updates;

/// <summary>
/// The slim bar "Wheelhouse 0.8.0 is available": asks at most once a week, after the start; What's New and Download open the
/// browser (Wheelhouse never downloads or runs anything itself). UI thread only.
/// </summary>
public sealed class UpdateBarViewModel : ObservableObject
{
    private readonly IUpdateChecker _checker;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Func<bool> _isBusy;
    private readonly IUiServices _ui;
    private readonly Version _current;
    private readonly Func<DateTimeOffset> _now;
    private readonly CancellationTokenSource _stop = new();
    private AppUpdate? _update;
    private bool _askedByHand, _checking, _isShown;

    /// <param name="isBusy">An iPod sync or CD import is running: the bar waits.</param>
    public UpdateBarViewModel(IUpdateChecker checker, AppSettings settings, Action save, Func<bool> isBusy, IUiServices ui, Version current, Func<DateTimeOffset>? now = null)
    {
        (_checker, _settings, _save, _isBusy, _ui, _current) = (checker, settings, save, isBusy, ui, current);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        WhatsNewCommand = new RelayCommand(() => { if (_update is { } u) _ui.OpenWebPage(u.Page); });
        DownloadCommand = new RelayCommand(() => { if (_update is { } u) _ui.OpenWebPage(u.Download); });
        SkipCommand = new RelayCommand(() =>
        {
            if (_update is not { } u) return;
            _settings.SkippedVersion = u.Version.ToString();
            _save();
            Show(null);
        });
        CloseCommand = new RelayCommand(() => Show(null));
        CheckNowCommand = new RelayCommand(() => _ = CheckNowAsync());
        ToggleWeeklyCommand = new RelayCommand(() =>
        {
            _settings.CheckForUpdates = !_settings.CheckForUpdates;
            _save();
            OnPropertyChanged(nameof(ChecksWeekly));
        });
    }

    /// <summary>The start of Wheelhouse goes first.</summary>
    public TimeSpan StartDelay { get; init; } = TimeSpan.FromSeconds(10);

    public RelayCommand WhatsNewCommand { get; }
    public RelayCommand DownloadCommand { get; }
    public RelayCommand SkipCommand { get; }
    public RelayCommand CloseCommand { get; }
    /// <summary>Help ▸ Check for Updates…</summary>
    public RelayCommand CheckNowCommand { get; }
    /// <summary>Help ▸ Check for Updates Every Week.</summary>
    public RelayCommand ToggleWeeklyCommand { get; }

    public bool ChecksWeekly => _settings.CheckForUpdates;

    public string Text => _update is { } u ? $"Wheelhouse {u.Version} is available. You have {_current}." : "";

    public bool IsShown
    {
        get => _isShown;
        private set => Set(ref _isShown, value);
    }

    /// <summary>After the start: shows what an earlier check found, or asks if a week has passed. Says nothing when it can't.</summary>
    public async Task StartAsync()
    {
        if (!_settings.CheckForUpdates) return;
        try
        {
            await Task.Delay(StartDelay, _stop.Token);
            if (_checking || _update is not null || !_settings.CheckForUpdates) return;   // asked by hand, or switched off, meanwhile
            if (UpdateRules.IsDue(_settings, _now()))
            {
                var result = await AskAsync();
                if (result.Answer != UpdateAnswer.Unreachable)
                {
                    if (result.Update is { } found && !IsSkipped(found.Version)) Show(found);
                    return;
                }
            }
            if (Remembered() is { } earlier && !IsSkipped(earlier.Version)) Show(earlier);
        }
        catch (OperationCanceledException) { /* Wheelhouse is closing */ }
    }

    /// <summary>Always answers: the bar (a skipped version too), or a message.</summary>
    public async Task CheckNowAsync()
    {
        if (_checking) return;
        try
        {
            var result = await AskAsync();
            if (result.Update is { } found) Show(found, byHand: true);
            else if (result.Answer == UpdateAnswer.UpToDate) _ui.ShowError("Check for Updates", $"You have the latest version of Wheelhouse ({_current}).");
            else _ui.ShowError("Check for Updates", "Couldn't reach GitHub. Check your internet connection and try again.");
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>A sync or CD import began or ended.</summary>
    public void Refresh() => IsShown = _update is not null && (_askedByHand || !_isBusy());

    public void Stop() => _stop.Cancel();

    private async Task<UpdateResult> AskAsync()
    {
        _checking = true;
        try
        {
            var result = await _checker.CheckAsync(_stop.Token);
            if (result.Answer == UpdateAnswer.Unreachable) return result;
            _settings.LastUpdateCheck = _now();
            _settings.FoundVersion = result.Update?.Version.ToString();
            _settings.FoundDownload = result.Update?.Download;
            _save();
            return result;
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>What the last check found, if it is still newer than this version. The address is checked again.</summary>
    private AppUpdate? Remembered()
    {
        if (UpdateRules.ReadVersion("v" + _settings.FoundVersion) is not { } version || version <= _current) return null;
        var page = UpdateRules.ReleasePage(version);
        return new AppUpdate(version, page, UpdateRules.OurAddress(_settings.FoundDownload) ?? page);
    }

    private bool IsSkipped(Version version) => UpdateRules.ReadVersion("v" + _settings.SkippedVersion) is { } skipped && version <= skipped;

    private void Show(AppUpdate? update, bool byHand = false)
    {
        (_update, _askedByHand) = (update, byHand);
        OnPropertyChanged(nameof(Text));
        Refresh();
    }
}
