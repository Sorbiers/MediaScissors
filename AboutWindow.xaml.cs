using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;

namespace AudioCutter;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var version = typeof(App).Assembly.GetName().Version;
        VersionLabel.Text = version is null ? "" : $"Version {version.Major}.{version.Minor}.{version.Build}";
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        { MessageBox.Show(this, "Could not open the link.\n\n" + exception.Message, "MediaScissors", MessageBoxButton.OK, MessageBoxImage.Error); }
        e.Handled = true;
    }
}
