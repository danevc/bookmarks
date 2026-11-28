using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Bookmarks;

class EditRow
{
    public string Label = "";
    public string Value = "";
    public bool Secret;
}

public partial class EditWindow : Window
{
    public Item Result { get; private set; } = null!;

    readonly Vault _vault;
    readonly string _id;
    readonly Item? _existing;
    readonly List<EditRow> _rows = new();
    ItemType _type = ItemType.Link;
    string _tab;

    public EditWindow(Vault vault, Item? existing, string tab, string folder)
    {
        InitializeComponent();
        Height = Math.Min(780, SystemParameters.WorkArea.Height - 40);
        _vault = vault;
        _existing = existing;
        _id = existing?.Id ?? Guid.NewGuid().ToString("N");
        _tab = existing?.Tab ?? tab;
        HeadText.Text = existing == null ? "Новая запись" : "Изменить запись";
        FolderBox.Text = existing != null ? existing.Folder : folder;

        if (existing != null)
        {
            NameBox.Text = existing.Name;
            DescBox.Text = existing.Description;
            AliasBox.Text = Vault.JoinAliases(existing.Aliases);
            AutoBox.Text = Vault.JoinAliases(existing.AutoAliases);
            _type = existing.Type;
            foreach (var f in existing.Fields)
                _rows.Add(new EditRow { Label = f.Label, Value = vault.Reveal(f), Secret = f.Secret });
        }

        foreach (var t in vault.Data.Tabs)
        {
            var name = t;
            var rb = new RadioButton { Content = name, Style = (Style)FindResource("Seg"), Margin = new Thickness(0, 0, 6, 6), IsChecked = name == _tab };
            rb.Checked += (_, _) => { _tab = name; BuildFolderChips(); };
            TabChips.Children.Add(rb);
        }
        BuildFolderChips();

        foreach (RadioButton rb in TypePanel.Children)
        {
            var t = Enum.Parse<ItemType>((string)rb.Tag);
            rb.IsChecked = t == _type;
            rb.Checked += (_, _) => { _type = t; Adjust(); Rebuild(); };
        }
        Adjust();
        Rebuild();
        Loaded += (_, _) => { Activate(); NameBox.Focus(); };
    }

    void BuildFolderChips()
    {
        FolderChips.Children.Clear();
        void Chip(string text, string path)
        {
            var b = new Button { Content = text, Style = (Style)FindResource("Chip"), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) => FolderBox.Text = path;
            FolderChips.Children.Add(b);
        }
        Chip("корень", "");
        foreach (var f in _vault.Data.Folders.Where(f => f.Tab == _tab).OrderBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase))
            Chip(f.Path, f.Path);
    }

    EditRow NewRow(int i) => _type == ItemType.Set
        ? i == 0 ? new EditRow { Label = "login" } : i == 1 ? new EditRow { Label = "password", Secret = true } : new EditRow()
        : new EditRow();

    // Приводим число и свойства строк к выбранному типу
    void Adjust()
    {
        int want = _type switch { ItemType.Launch => 2, ItemType.Set => Math.Max(_rows.Count, 2), _ => 1 };
        while (_rows.Count < want) _rows.Add(NewRow(_rows.Count));
        while (_rows.Count > want) _rows.RemoveAt(_rows.Count - 1);
        if (_type != ItemType.Set) foreach (var r in _rows) r.Secret = false;
        if (_type == ItemType.Secret) _rows[0].Secret = true;
        if (_type == ItemType.Set)
        {
            // первое значение по умолчанию: login, не скрыто; второе: password, скрыто
            if (_rows[0].Label.Length == 0) { _rows[0].Label = "login"; _rows[0].Secret = false; }
            if (_rows.Count > 1 && _rows[1].Label.Length == 0 && _rows[1].Value.Length == 0) { _rows[1].Label = "password"; _rows[1].Secret = true; }
        }
    }

    void Rebuild()
    {
        FieldsPanel.Children.Clear();
        AddField.Visibility = _type == ItemType.Set ? Visibility.Visible : Visibility.Collapsed;
        ValuesCaption.Visibility = _type == ItemType.Set ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < _rows.Count; i++) FieldsPanel.Children.Add(BuildRow(_rows[i], i));
    }

    FrameworkElement ValueBox(EditRow r)
    {
        if (!r.Secret)
        {
            var tb = new TextBox { Text = r.Value };
            tb.TextChanged += (_, _) => r.Value = tb.Text;
            return tb;
        }

        // Скрытое поле: при наведении мыши значение показывается
        var host = new Grid { Background = Brushes.Transparent };
        var pb = new PasswordBox { Password = r.Value };
        var peek = new TextBox { Text = r.Value, Visibility = Visibility.Collapsed };
        bool sync = false;
        pb.PasswordChanged += (_, _) => { if (sync) return; sync = true; r.Value = pb.Password; peek.Text = pb.Password; sync = false; };
        peek.TextChanged += (_, _) => { if (sync) return; sync = true; r.Value = peek.Text; pb.Password = peek.Text; sync = false; };

        void Reveal(bool on)
        {
            peek.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            pb.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        }
        host.MouseEnter += (_, _) =>
        {
            bool hadFocus = pb.IsKeyboardFocusWithin;
            Reveal(true);
            if (hadFocus) { peek.Focus(); peek.CaretIndex = peek.Text.Length; }
        };
        host.MouseLeave += (_, _) => { if (!peek.IsKeyboardFocusWithin) Reveal(false); };
        peek.LostKeyboardFocus += (_, _) => { if (!host.IsMouseOver) Reveal(false); };

        host.Children.Add(pb);
        host.Children.Add(peek);
        return host;
    }

    UIElement BuildRow(EditRow r, int i)
    {
        if (_type != ItemType.Set)
        {
            var caption = _type switch
            {
                ItemType.Link => "Адрес",
                ItemType.Text => "Текст",
                ItemType.Secret => "Секрет (зашифрован; при наведении мыши виден)",
                _ => i == 0 ? "Программа или файл" : "Аргументы (необязательно)"
            };
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            sp.Children.Add(new TextBlock { Text = caption, Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 0, 0, 3) });
            sp.Children.Add(ValueBox(r));
            return sp;
        }

        var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBox { Text = r.Label };
        label.TextChanged += (_, _) => r.Label = label.Text;
        g.Children.Add(label);

        var value = ValueBox(r);
        value.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(value, 1);
        g.Children.Add(value);

        var chk = new CheckBox { Content = "скрыть", IsChecked = r.Secret, Margin = new Thickness(10, 0, 0, 0) };
        chk.Click += (_, _) => { r.Secret = chk.IsChecked == true; Rebuild(); };
        Grid.SetColumn(chk, 2);
        g.Children.Add(chk);

        if (_rows.Count > 1)
        {
            var del = new Button { Content = "✕", Style = (Style)FindResource("Chip"), Margin = new Thickness(6, 0, 0, 0) };
            del.Click += (_, _) => { _rows.Remove(r); Rebuild(); };
            Grid.SetColumn(del, 3);
            g.Children.Add(del);
        }
        return g;
    }

    void OnAddField(object sender, RoutedEventArgs e)
    {
        _rows.Add(new EditRow());
        Rebuild();
    }

    void OnSave(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { Error.Text = "Введи название."; return; }
        if (_type != ItemType.Set && _rows[0].Value.Trim().Length == 0) { Error.Text = "Заполни значение."; return; }
        var rows = _rows.Where(r => r.Value.Length > 0).ToList();
        if (rows.Count == 0) { Error.Text = "Заполни хотя бы одно значение."; return; }
        if (rows.Any(r => r.Secret) && !App.EnsureUnlocked(this)) return;

        Result = new Item
        {
            Id = _id,
            Name = name,
            Description = DescBox.Text.Trim(),
            Aliases = Vault.ParseAliases(AliasBox.Text),
            AutoAliases = Vault.ParseAliases(AutoBox.Text),
            Pinned = _existing?.Pinned ?? false,
            UseCount = _existing?.UseCount ?? 0,
            LastUsed = _existing?.LastUsed,
            Tab = _tab,
            Folder = Vault.Normalize(FolderBox.Text),
            Type = _type,
            Fields = rows.Select(r => new Field
            {
                Label = _type == ItemType.Set ? r.Label.Trim() : "",
                Secret = r.Secret,
                Value = r.Secret ? _vault.Seal(r.Value) : r.Value
            }).ToList()
        };
        DialogResult = true;
    }
}
