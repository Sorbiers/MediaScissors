using System.Windows;

namespace AudioCutter;

public partial class TagsWindow : Window
{
    public string TitleValue => TitleBox.Text.Trim();
    public string ArtistValue => ArtistBox.Text.Trim();
    public string AlbumValue => AlbumBox.Text.Trim();

    public TagsWindow(AudioTools.TrackTags tags)
    {
        InitializeComponent();
        TitleBox.Text = tags.Title ?? "";
        ArtistBox.Text = tags.Artist ?? "";
        AlbumBox.Text = tags.Album ?? "";
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
