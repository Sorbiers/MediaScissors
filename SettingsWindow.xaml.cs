using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace AudioCutter;

public partial class SettingsWindow : Window
{
    public AppSettings Result { get; }

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        Result = settings.Copy();
        KeepNumber.IsChecked = Result.KeepNumber;
        AddBitrate.IsChecked = Result.AddBitrate;
        AddLanguage.IsChecked = Result.AddLanguage;
        UseUnderscores.IsChecked = Result.UseUnderscores;
        Transliterate.IsChecked = Result.Transliterate;
        BasicMode.IsChecked = !Result.UseMask;
        MaskMode.IsChecked = Result.UseMask;
        MaskBox.Text = Result.FilenameMask;
        AskMode.IsChecked = Result.SaveMode == "Ask";
        SourceMode.IsChecked = Result.SaveMode == "Source";
        FolderMode.IsChecked = Result.SaveMode == "Folder";
        if (AskMode.IsChecked != true && SourceMode.IsChecked != true && FolderMode.IsChecked != true) AskMode.IsChecked = true;
        FolderBox.Text = Result.SaveFolder;
        DefaultPause.Text = Result.DefaultPause;
        AddTags.IsChecked = Result.AddTags;
        AddCoverArt.IsChecked = Result.AddCoverArt;
        RecognitionDevice.SelectedIndex = Result.RecognitionDevice == "cpu" ? 1 : Result.RecognitionDevice == "cuda" ? 2 : 0;
        DefaultArtist.Text = Result.DefaultArtist;
        DefaultAlbum.Text = Result.DefaultAlbum;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the output folder", Multiselect = false };
        if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(this) == true) { FolderBox.Text = dialog.FolderName; FolderMode.IsChecked = true; }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!SettingsStore.TryParsePause(DefaultPause.Text, out _)) { MessageBox.Show(this, "Enter auto or a pause from 0.001 to 86400 seconds.", "Invalid pause", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (MaskMode.IsChecked == true && string.IsNullOrWhiteSpace(MaskBox.Text)) { MessageBox.Show(this, "Enter a filename mask.", "Invalid mask", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (FolderMode.IsChecked == true && !Directory.Exists(FolderBox.Text)) { MessageBox.Show(this, "Choose an existing output folder.", "Invalid folder", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        Result.KeepNumber = KeepNumber.IsChecked == true;
        Result.AddBitrate = AddBitrate.IsChecked == true;
        Result.AddLanguage = AddLanguage.IsChecked == true;
        Result.UseUnderscores = UseUnderscores.IsChecked == true;
        Result.Transliterate = Transliterate.IsChecked == true;
        Result.UseMask = MaskMode.IsChecked == true;
        Result.FilenameMask = MaskBox.Text.Trim();
        Result.SaveMode = FolderMode.IsChecked == true ? "Folder" : SourceMode.IsChecked == true ? "Source" : "Ask";
        Result.SaveFolder = FolderBox.Text.Trim();
        Result.DefaultPause = string.IsNullOrWhiteSpace(DefaultPause.Text) ? "auto" : DefaultPause.Text.Trim();
        Result.AddTags = AddTags.IsChecked == true;
        Result.AddCoverArt = AddCoverArt.IsChecked == true;
        Result.RecognitionDevice = (RecognitionDevice.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "auto";
        Result.DefaultArtist = DefaultArtist.Text.Trim();
        Result.DefaultAlbum = DefaultAlbum.Text.Trim();
        DialogResult = true;
    }
}
