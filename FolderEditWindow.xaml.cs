using System.Collections.Generic;
using System.Windows;

namespace Bookmarks;

public partial class FolderEditWindow : Window
{
    public string NewName => NameBox.Text.Trim();
    public List<string> Aliases => Vault.ParseAliases(AliasBox.Text);
    public List<string> AutoAliases => Vault.ParseAliases(AutoBox.Text);

    public FolderEditWindow(string name, IEnumerable<string> aliases, IEnumerable<string> auto)
    {
        InitializeComponent();
        NameBox.Text = name;
        AliasBox.Text = Vault.JoinAliases(aliases);
        AutoBox.Text = Vault.JoinAliases(auto);
        Loaded += (_, _) => { Activate(); NameBox.Focus(); NameBox.SelectAll(); };
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        if (NewName.Length == 0) { Error.Text = "Введи название."; return; }
        DialogResult = true;
    }
}
