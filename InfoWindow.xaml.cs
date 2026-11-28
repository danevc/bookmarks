using System.Windows;

namespace Bookmarks;

public partial class InfoWindow : Window
{
    public InfoWindow(string title, string text, string okText)
    {
        InitializeComponent();
        HeadText.Text = title;
        Body.Text = text;
        OkBtn.Content = okText;
        Loaded += (_, _) => Activate();
    }

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
