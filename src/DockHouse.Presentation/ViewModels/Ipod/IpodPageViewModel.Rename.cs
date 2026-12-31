using DockHouse.IPod.Device;
using DockHouse.Presentation.Mvvm;
using DockHouse.Presentation.Sync;

namespace DockHouse.Presentation.ViewModels;

/// <summary>Renaming the iPod: a click on its name on the page, or Rename… in the sidebar's menu.</summary>
public sealed partial class IpodPageViewModel
{
    public RelayCommand RenameCommand { get; }

    /// <summary>The drive name that DockHouse gave this iPod: seeing it on the drive doesn't mean another iPod came.</summary>
    internal string? GivenVolumeLabel { get; private set; }

    internal Task RenameAsync()
    {
        if (WhyNotChange() is not null || _identity is not { } identity) return Task.CompletedTask;
        var answer = _ui.Prompt("Rename iPod", "What should your iPod be called?", Name);
        var name = new string((answer ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0 || name == Name) return Task.CompletedTask;
        // The window is modal, but an unplug can still close this page while it is open.
        if (WhyNotChange() is not null || _identity != identity) return Task.CompletedTask;
        GivenVolumeLabel = IpodVolumeLabel.For(name);
        return RunWorkAsync(IpodWork.Rename, "Renaming your iPod", (progress, ct) => _access.Rename(Root, identity, name, progress, ct));
    }
}
