using System.Windows;

namespace Bookmarks;

public partial class PromptWindow : Window
{
    public string Value => Box.Text.Trim();

    public PromptWindow(string title, string caption, string initial)
    {
        InitializeComponent();
        HeadText.Text = title;
        CaptionText.Text = caption;
        Box.Text = initial;
        Loaded += (_, _) => { Activate(); Box.Focus(); Box.SelectAll(); };
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        if (Value.Length == 0) return;
        DialogResult = true;
    }
}
