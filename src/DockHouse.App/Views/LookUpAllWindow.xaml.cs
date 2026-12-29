using System.ComponentModel;
using System.Windows;
using DockHouse.Presentation.ViewModels;

namespace DockHouse.App.Views;

/// <summary>Look Up All (layout only; the logic is in LookUpAllViewModel).</summary>
public partial class LookUpAllWindow : Window
{
    public LookUpAllWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && DataContext is LookUpAllViewModel vm) e.Cancel = !vm.CanClose();
    }
}
