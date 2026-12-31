using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DockHouse.App.Views;

/// <summary>Playback settings. Changes apply as you make them; Done (or Esc) just closes the window.</summary>
public partial class PlaybackSettingsWindow : Window
{
    public PlaybackSettingsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    private void OnDone(object sender, RoutedEventArgs e) => Close();

    /// <summary>The wheel over a closed drop-down scrolls the window; WPF would change the setting when the drop-down has the focus.</summary>
    private void OnComboWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } combo || VisualTreeHelper.GetParent(combo) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = combo });
    }
}
