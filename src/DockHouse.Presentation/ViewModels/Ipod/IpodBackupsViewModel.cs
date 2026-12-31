using System.Collections.ObjectModel;
using DockHouse.Core.Util;
using DockHouse.IPod.Device;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Sync;

namespace DockHouse.Presentation.ViewModels;

/// <summary>One backup in the list.</summary>
public sealed class IpodBackupRowViewModel : ObservableObject
{
    private readonly IpodBackupsViewModel _owner;

    internal IpodBackupRowViewModel(IpodBackupsViewModel owner, IpodBackupInfo info, bool isMine, string? heading)
    {
        (_owner, Info, IsMine, Heading) = (owner, info, isMine, heading);
        _isKept = info.Label.Kept;
    }

    public IpodBackupInfo Info { get; }
    /// <summary>Of the iPod this page is about.</summary>
    public bool IsMine { get; }
    /// <summary>"From an unknown iPod" above the first of a group, else null.</summary>
    public string? Heading { get; }
    public string DateText => IpodBackupText.When(Info.Made);
    public string SongsText => IpodBackupText.Holds(Info.Label);
    public string PlaylistsText => Info.Label.Playlists is { } n ? TimeFormat.Count(n, "playlist", "playlists") : "";
    public string SizeText => TimeFormat.Size(Info.Bytes);
    public string ReasonText => IpodBackupText.Reason(Info.Label.Reason);
    /// <summary>For screen readers.</summary>
    public string Spoken => string.Join(", ", new[] { DateText, SongsText, PlaylistsText, SizeText, ReasonText, Heading ?? "" }.Where(s => s.Length > 0));

    private bool _isKept;
    public bool IsKept
    {
        get => _isKept;
        set
        {
            if (_isKept == value) return;
            _isKept = value;
            OnPropertyChanged();
            _owner.Keep(this, value);
        }
    }

    /// <summary>The label couldn't be saved: shows what is true.</summary>
    internal void ShowKept(bool kept)
    {
        _isKept = kept;
        OnPropertyChanged(nameof(IsKept));
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set { if (Set(ref _isSelected, value)) _owner.SelectionChanged(); }
    }
}

/// <summary>The iPod page's Backups tab: the list and its buttons. What they do runs in <see cref="IpodPageViewModel"/>.</summary>
public sealed class IpodBackupsViewModel : ObservableObject
{
    private readonly IpodPageViewModel _page;

    internal IpodBackupsViewModel(IpodPageViewModel page)
    {
        _page = page;
        BackUpCommand = new RelayCommand(() => _ = page.BackUpNowAsync(), () => BackUpOffReason is null);
        RestoreCommand = new RelayCommand(() => _ = page.RestoreAsync(Selected[0].Info), () => RestoreOffReason is null);
        DeleteCommand = new RelayCommand(() => _ = page.DeleteBackupsAsync(Selected.Select(r => r.Info).ToList()), () => CanChange && Selected.Count > 0);
        ShowCommand = new RelayCommand(() => page.ShowBackup(Selected[0].Info), () => Selected.Count == 1);
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IpodPageViewModel.CanSync) or nameof(IpodPageViewModel.IsSyncing) or nameof(IpodPageViewModel.IsLoading)) Raise();
        };
    }

    public ObservableCollection<IpodBackupRowViewModel> Rows { get; } = [];
    internal IReadOnlyList<IpodBackupRowViewModel> Selected => Rows.Where(r => r.IsSelected).ToList();

    public string About => IpodBackupText.About;
    public string Rule => IpodBackupText.Rule;

    private string _totalText = "";
    public string TotalText { get => _totalText; private set => Set(ref _totalText, value); }

    private bool _isReady;
    /// <summary>The list has been read.</summary>
    public bool IsReady { get => _isReady; private set => Set(ref _isReady, value); }

    private bool _isWorking;
    /// <summary>A backup is being compared with the iPod, or backups are being deleted.</summary>
    public bool IsWorking
    {
        get => _isWorking;
        internal set { if (Set(ref _isWorking, value)) Raise(); }
    }

    private bool CanChange => !_isWorking && !_page.IsSyncing;

    public RelayCommand BackUpCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ShowCommand { get; }

    public string? BackUpOffReason => _isWorking ? IpodPageText.BusyNow : _page.WhyNoBackup();

    public string? RestoreOffReason => _isWorking ? IpodPageText.BusyNow
        : _page.WhyNotRestore() ?? (Selected.Count != 1 ? IpodBackupText.ChooseOne : Selected[0].IsMine ? null : IpodBackupText.NotThisIpod);

    /// <summary>"Delete old backups automatically and keep the last" 10, 5 or 3. Turning it on asks first, when there is something to delete.</summary>
    public bool CleansUp
    {
        get => _page.Options.Settings.IpodBackupCleanup == true;
        set
        {
            if (value == CleansUp) return;
            _ = _page.SetCleanUpAsync(value);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<int> Limits => IpodBackupStore.Limits;

    /// <summary>How many backups of each iPod stay. A lower number asks first, when some have to go.</summary>
    public int Limit
    {
        get => _page.BackupLimit;
        set
        {
            if (value != Limit) _ = _page.SetBackupLimitAsync(value);
        }
    }

    public bool CanSetLimit => CleansUp && CanChange;

    internal void CleansUpChanged()
    {
        OnPropertyChanged(nameof(CleansUp));
        OnPropertyChanged(nameof(Limit));
        OnPropertyChanged(nameof(CanSetLimit));
    }

    internal void Show(IReadOnlyList<IpodBackupInfo> all, string? identity)
    {
        var chosen = Selected.Select(r => r.Info.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Rows.Clear();
        // This iPod's first, then the unknown ones (no iPod's page would show them otherwise); each newest first.
        // Another iPod's are left out: they show on its own page.
        bool IsMine(IpodBackupInfo b) => IIpodBackups.IsOf(b, identity);
        var shown = all.Where(b => IsMine(b) || b.Label.Owner is null).OrderByDescending(IsMine).ToList();
        var wasMine = true;
        foreach (var b in shown)
        {
            var isMine = IsMine(b);
            Rows.Add(new IpodBackupRowViewModel(this, b, isMine, wasMine && !isMine ? IpodBackupText.Unknown : null) { IsSelected = chosen.Contains(b.Folder) });
            wasMine = isMine;
        }
        TotalText = IpodBackupText.Total(shown);
        IsReady = true;
        SelectionChanged();
    }

    internal void Keep(IpodBackupRowViewModel row, bool kept) => _ = _page.KeepBackupAsync(row, kept);

    internal void SelectionChanged() => Raise();

    private void Raise()
    {
        OnPropertyChanged(nameof(BackUpOffReason));
        OnPropertyChanged(nameof(RestoreOffReason));
        OnPropertyChanged(nameof(CanSetLimit));
        foreach (var c in new[] { BackUpCommand, RestoreCommand, DeleteCommand, ShowCommand }) c.RaiseCanExecuteChanged();
    }
}
