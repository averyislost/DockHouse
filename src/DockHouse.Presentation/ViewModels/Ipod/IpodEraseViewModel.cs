using DockHouse.Core.Util;
using DockHouse.IPod.Device;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Sync;

namespace DockHouse.Presentation.ViewModels;

/// <summary>
/// The window that Erase… opens: music and media only, or everything; what each deletes; and Erase now. UI thread only.
/// </summary>
public sealed class IpodEraseViewModel : ObservableObject
{
    /// <param name="notInLibrary">How many things on the iPod the library doesn't have; null = there's no song list to tell by.</param>
    public IpodEraseViewModel(string ipodName, IpodDiskContents disk, int? notInLibrary, bool unsyncedPlays, bool hasRockbox)
    {
        Title = IpodEraseText.EraseTitle;
        Name = ipodName;
        var media = disk.Media.Sum(f => f.Bytes);
        MediaSize = TimeFormat.Size(media);
        EverythingSize = TimeFormat.Size(media + disk.Other.Sum(f => f.Bytes));
        MediaLine = IpodEraseText.MediaLine(disk);
        EverythingLine = IpodEraseText.EverythingLine(disk);
        OtherNames = IpodEraseText.OtherNames(disk);
        var warnings = new List<string>();
        if (notInLibrary is null) { if (disk.MediaFiles.Any()) warnings.Add(IpodEraseText.UnknownSongs); }
        else if (notInLibrary > 0) warnings.Add(IpodEraseText.NotInLibrary(notInLibrary.Value));
        if (unsyncedPlays) warnings.Add(IpodEraseText.UnsyncedPlays);
        Warnings = warnings;
        Notes = [.. notInLibrary is null ? Array.Empty<string>() : [IpodEraseText.BackupNote], IpodEraseText.SoftwareNote, .. hasRockbox ? new[] { IpodEraseText.RockboxNote } : []];
        ConfirmCommand = new RelayCommand(Confirm, () => !IsClosed);
    }

    public string Title { get; }
    /// <summary>The iPod's name, so it is clear which one.</summary>
    public string Name { get; }
    /// <summary>How much each choice deletes in all.</summary>
    public string MediaSize { get; }
    public string EverythingSize { get; }
    public string MediaLine { get; }
    public string EverythingLine { get; }
    /// <summary>Tooltip of the full wipe, or null.</summary>
    public string? OtherNames { get; }
    public IReadOnlyList<string> Warnings { get; }
    public IReadOnlyList<string> Notes { get; }

    private IpodEraseKind _kind = IpodEraseKind.MusicAndMedia;
    public IpodEraseKind Kind => _kind;

    public bool IsMedia { get => _kind == IpodEraseKind.MusicAndMedia; set { if (value) Choose(IpodEraseKind.MusicAndMedia); } }
    public bool IsEverything { get => _kind == IpodEraseKind.Everything; set { if (value) Choose(IpodEraseKind.Everything); } }

    private void Choose(IpodEraseKind kind)
    {
        if (_kind == kind) return;
        _kind = kind;
        OnPropertyChanged(nameof(IsMedia));
        OnPropertyChanged(nameof(IsEverything));
    }

    public RelayCommand ConfirmCommand { get; }
    /// <summary>Erase now was pressed; false = Cancel.</summary>
    public bool Accepted { get; private set; }
    public bool IsClosed { get; private set; }
    /// <summary>The window should close: the button was pressed, or the page went away (the iPod was unplugged).</summary>
    public event EventHandler? Closed;

    private void Confirm()
    {
        if (IsClosed) return;
        Accepted = true;
        Close();
    }

    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        ConfirmCommand.RaiseCanExecuteChanged();
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
