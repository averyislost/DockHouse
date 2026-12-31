using System.Windows;
using DockHouse.Presentation.ViewModels;

namespace DockHouse.App.Views;

/// <summary>Erase… on the iPod page (layout and closing only; the logic is in IpodEraseViewModel). Cancel, Esc, Enter or the X closes it and nothing happens.</summary>
public partial class IpodEraseWindow : Window
{
    private bool _closing;

    public IpodEraseWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is IpodEraseViewModel old) old.Closed -= OnErased;
            if (e.NewValue is IpodEraseViewModel now) now.Closed += OnErased;
        };
        // The page went away before the window showed.
        Loaded += (_, _) => { if (DataContext is IpodEraseViewModel { IsClosed: true }) OnErased(this, EventArgs.Empty); };
        Closing += (_, _) => _closing = true;
    }

    private void OnErased(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (!_closing) Close();
    });
}
