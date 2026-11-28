using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Bookmarks;

public partial class ExportWindow : Window
{
    readonly Vault _vault;

    public ExportWindow(Vault vault)
    {
        InitializeComponent();
        _vault = vault;
        foreach (var c in new[] { ChkLinks, ChkLogins, ChkExisting }) c.Click += (_, _) => Refresh();
        Refresh();
        Loaded += (_, _) => Activate();
    }

    ExportOptions Opts => new(ChkLinks.IsChecked == true, ChkLogins.IsChecked == true, ChkExisting.IsChecked == true);

    void Refresh()
    {
        var entries = AliasIO.BuildEntries(_vault, Opts);
        int parts = AliasIO.PartCount(entries.Count);
        int folders = entries.Count(e => e.Kind == "folder");
        Summary.Text = $"Записей: {entries.Count - folders}, папок: {folders}. Файлов: {parts} (по {AliasIO.ChunkSize} элементов). Так выглядит начало:";
        Preview.Text = AliasIO.ToJson(entries.Take(4), 1, parts) + (entries.Count > 4 ? "\n..." : "");
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Куда сохранить экспорт",
            FileName = "bookmarks-export.json",
            Filter = "JSON|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var files = AliasIO.WriteFiles(dlg.FileName, AliasIO.BuildEntries(_vault, Opts), ChkPrompt.IsChecked == true);
            Toast.Show("Экспорт готов", $"Файлов: {files.Count}. Загрузи в нейросеть JSON вместе с промптом.");
            DialogResult = true;
        }
        catch (Exception ex) { Error.Text = "Не удалось сохранить: " + ex.Message; }
    }

    void OnCopyPrompt(object sender, RoutedEventArgs e)
    {
        ClipboardUtil.CopyText(AliasIO.Prompt());
        Toast.Show("Промпт скопирован");
    }
}
