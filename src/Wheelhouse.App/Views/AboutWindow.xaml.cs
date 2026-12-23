using System.Windows;
using System.Windows.Navigation;

namespace Wheelhouse.App.Views;

/// <summary>Help ▸ About Wheelhouse: the logo, the version and where the library is kept.</summary>
public partial class AboutWindow : Window
{
    private readonly Action<string> _openPage;

    /// <param name="openPage">Opens a web page in the browser.</param>
    public AboutWindow(Action<string> openPage)
    {
        _openPage = openPage;
        InitializeComponent();
        SourceInitialized += (_, _) => Interop.NativeMethods.SetDarkTitleBar(this, App.IsDark);
        VersionText.Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        FolderText.Text = App.DataFolder;
    }

    private void OnLink(object sender, RequestNavigateEventArgs e)
    {
        _openPage(e.Uri.AbsoluteUri);
        e.Handled = true;
    }
}
