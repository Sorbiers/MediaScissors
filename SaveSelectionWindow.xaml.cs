using System.Windows;

namespace AudioCutter;

public partial class SaveSelectionWindow : Window
{
    public bool Merge => MergeOption.IsChecked == true;
    public bool Video => VideoOption.IsChecked == true;

    public SaveSelectionWindow(bool hasVideo)
    {
        InitializeComponent();
        VideoOption.IsEnabled = hasVideo;
        if (!hasVideo) VideoOption.ToolTip = "The source has no video.";
    }

    private void Continue_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
