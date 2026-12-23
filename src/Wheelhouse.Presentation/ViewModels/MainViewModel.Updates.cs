using Wheelhouse.Presentation.Updates;

namespace Wheelhouse.Presentation.ViewModels;

public sealed partial class MainViewModel
{
    // ================= The update message (the bar above the status bar, Help ▸ Check for Updates) =================

    /// <summary>Null until <see cref="AttachUpdates"/>.</summary>
    public UpdateBarViewModel? Updates { get; private set; }

    /// <summary>Call once, before the window is made. Nothing is asked until the bar's StartAsync or the menu.</summary>
    public UpdateBarViewModel AttachUpdates(IUpdateChecker checker, Version current)
    {
        if (Updates is not null) throw new InvalidOperationException("Updates are already attached.");
        var bar = new UpdateBarViewModel(checker, _settings, SaveSettings, () => IsBusyWithDevices, _ui, current);
        PropertyChanged += (_, change) => { if (change.PropertyName == nameof(IsBusyWithDevices)) bar.Refresh(); };
        Updates = bar;
        OnPropertyChanged(nameof(Updates));
        return bar;
    }
}
