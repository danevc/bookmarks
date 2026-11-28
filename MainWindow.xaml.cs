using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace Bookmarks;

public abstract class Row
{
    public int Depth { get; init; }
    public Thickness Indent => new(Depth * 18, 0, 0, 0);
    public virtual bool IsSection => false;
    public string Key { get; set; } = ""; // снимок содержимого строки, см. MainWindow.Patch
}

public class SectionRow : Row
{
    public string Title { get; init; } = "";
    public override bool IsSection => true;
}

// Заметка, показанная прямо в строке свёрнутой папки
public class InlineNote
{
    public Item Item { get; init; } = null!;
    public string Name => Item.Name;
    public string Hint => Item.Description.Length > 0 ? Item.Description : Item.Subtitle;
    public Visibility HintVisibility => Hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

public class FolderRow : Row
{
    public FolderEntry Entry { get; init; } = null!;
    public int Count { get; init; }
    public bool Full { get; init; }          // в результатах поиска: полный путь и иконка папки
    public string Where { get; init; } = "";
    public List<InlineNote>? Inline { get; init; }
    public string Name => Full ? Entry.Path.Replace("/", " / ") : Vault.NameOf(Entry.Path);
    public string Arrow => Full ? "\uE8B7" : Entry.Collapsed ? "\uE76C" : "\uE70D";
    public Visibility InlineVisibility => Inline != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CountVisibility => Inline == null ? Visibility.Visible : Visibility.Collapsed;
}

public class ItemRow : Row
{
    public Item Item { get; init; } = null!;
    public string Where { get; init; } = "";
    public string Name => Item.Name;
    public string Glyph => Item.Glyph;
    public string Hint => Item.Description.Length > 0 ? Item.Description : Item.Subtitle;
    public Visibility PinVisibility => Item.Pinned ? Visibility.Visible : Visibility.Collapsed;
}

// Внутренний буфер приложения для копирования/вырезания записей и папок
public sealed record Board(bool Cut, List<Item> Items, List<FolderEntry> Folders);

public partial class MainWindow : Window
{
    static Board? _board;

    readonly bool _window;  // режим "как обычное окно"
    int _modal;             // >0 пока открыт диалог: не прячем окно при потере фокуса
    int _seen;              // версия данных, по которой построен список
    object? _anchorKey;     // начало диапазона для Shift: сама запись/папка, номер строки меняется при раскрытии папок
    int _cursor = -1;       // текущая строка при движении стрелками
    string _tab;            // "" = главная

    public MainWindow(bool windowMode = false)
    {
        InitializeComponent();
        _window = windowMode;
        _tab = App.Vault.Data.LastTab;
        if (_window) ApplyWindowChrome();
        else SourceInitialized += (_, _) => Native.RoundedPopup(new WindowInteropHelper(this).Handle);

        _settle.Tick += (_, _) => { _settle.Stop(); StopAnimations(); };
        _hideTimer.Tick += (_, _) => FinishHide();
        Deactivated += (_, _) => { if (!_window && _modal == 0) HideSoft(); };
        Search.TextChanged += (_, _) =>
        {
            Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Reload();
        };
        List.PreviewMouseLeftButtonDown += OnListDown;
        List.PreviewMouseLeftButtonUp += OnListClick;
        List.PreviewMouseRightButtonDown += OnListRightDown;
        BuildTabs();
        if (_window) Reload();
    }

    // Обычное окно: заголовок, сворачивание, Alt+Tab, не прячется при потере фокуса
    void ApplyWindowChrome()
    {
        WindowStyle = WindowStyle.SingleBorderWindow;
        AllowsTransparency = false;
        Background = (Brush)FindResource("Bg");
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        Topmost = false;
        Width = 780;
        Height = 680;
        MinWidth = 460;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Root.Margin = new Thickness(0);
        Glass.Effect = null;
        Glass.CornerRadius = new CornerRadius(0);
        Glass.BorderThickness = new Thickness(0);
        Glass.Background = (Brush)FindResource("Bg");
        SourceInitialized += (_, _) => Native.DarkTitleBar(new WindowInteropHelper(this).Handle);
        Activated += (_, _) => { if (_seen != App.Vault.Version) Reload(); Search.Focus(); };
    }

    T Modal<T>(Func<T> f) { _modal++; try { return f(); } finally { _modal--; } }
    void Refocus() { Activate(); Search.Focus(); }
    void Dismiss() { if (!_window) HideSoft(); }
    void SaveData() { App.Vault.Save(); _seen = App.Vault.Version; }
    string NewItemTab => _tab.Length > 0 ? _tab : App.Vault.Data.Tabs[0];

    public void Toggle() { if (IsVisible && !_hiding) HideSoft(); else Popup(); }

    // Прозрачное окно после Hide() при следующем Show() сначала показывает свой последний кадр
    // (старый список), и только потом WPF рисует новый - это и выглядело как подёргивание.
    // Поэтому прячем в два шага: сначала окно становится полностью прозрачным и этот кадр
    // успевает отрисоваться, потом Hide(). Тогда "старый кадр" при показе невидим.
    bool _hiding;
    readonly System.Windows.Threading.DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    void HideSoft()
    {
        if (!IsVisible || _hiding) return;
        _hiding = true;
        StopAnimations();
        Root.Opacity = 0;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    void FinishHide()
    {
        _hideTimer.Stop();
        if (!_hiding) return;
        _hiding = false;
        Hide();
    }

    public void Popup()
    {
        _hideTimer.Stop();
        _hiding = false;
        Search.Text = "";
        Reload();
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top + wa.Height * 0.10;
        StopAnimations(); // окно появляется сразу целиком, без fade: на прозрачном окне с тенью fade сам дёргается
        Show();
        Activate();
        Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        Search.Focus();
        Keyboard.Focus(Search);
    }

    // Анимация списка при смене вкладки: FillBehavior.Stop, после конца прозрачность возвращается к 1.
    // Плюс страховка таймером: если анимация застряла, через 300 мс снимаем её принудительно.
    readonly System.Windows.Threading.DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(300) };

    void AnimateList()
    {
        List.Opacity = 1;
        List.BeginAnimation(OpacityProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop });
        Settle();
    }

    void Settle() { _settle.Stop(); _settle.Start(); }

    void StopAnimations()
    {
        Root.BeginAnimation(OpacityProperty, null);
        List.BeginAnimation(OpacityProperty, null);
        ((TranslateTransform)Root.RenderTransform).BeginAnimation(TranslateTransform.YProperty, null);
        Root.Opacity = 1;
        List.Opacity = 1;
    }

    // ---------- вкладки ----------
    void BuildTabs()
    {
        TabsPanel.Children.Clear();
        TabsPanel.Children.Add(MakeTab(Vault.HomeName, "", null));
        foreach (var t in App.Vault.Data.Tabs) TabsPanel.Children.Add(MakeTab(t, t, TabMenu(t)));
        var add = new Button { Content = "+", Style = (Style)FindResource("Chip"), Margin = new Thickness(2, 0, 0, 4), Padding = new Thickness(9, 2, 9, 2), Focusable = false };
        add.Click += (_, _) => NewTab();
        TabsPanel.Children.Add(add);
    }

    RadioButton MakeTab(string title, string key, ContextMenu? menu)
    {
        var rb = new RadioButton { Content = title, Style = (Style)FindResource("TabBtn"), IsChecked = key == _tab };
        rb.Checked += (_, _) =>
        {
            _tab = key;
            App.Vault.Data.LastTab = key;
            SaveData();
            Reload();
            AnimateList();
        };
        if (menu != null) rb.ContextMenu = menu;
        return rb;
    }

    static MenuItem MI(string header, Action a, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += (_, _) => a();
        return mi;
    }

    ContextMenu TabMenu(string t)
    {
        var tabs = App.Vault.Data.Tabs;
        int idx = tabs.IndexOf(t);
        var m = new ContextMenu();
        m.Items.Add(MI("Переименовать", () => RenameTab(t)));
        m.Items.Add(MI("Сдвинуть влево", () => MoveTab(t, -1), idx > 0));
        m.Items.Add(MI("Сдвинуть вправо", () => MoveTab(t, 1), idx < tabs.Count - 1));
        m.Items.Add(MI("Удалить вкладку", () => DeleteTab(t), tabs.Count > 1));
        return m;
    }

    void MoveTab(string t, int dir)
    {
        if (!App.Vault.MoveTab(t, dir)) return;
        SaveData();
        BuildTabs();
    }

    string? Ask(string title, string caption, string initial)
    {
        var d = new PromptWindow(title, caption, initial) { Owner = this };
        return Modal(() => d.ShowDialog()) == true ? d.Value : null;
    }

    void NewTab()
    {
        var n = Ask("Новая вкладка", "Название", "");
        if (n != null)
        {
            if (App.Vault.AddTab(n))
            {
                _tab = n.Trim();
                App.Vault.Data.LastTab = _tab;
                SaveData();
                BuildTabs();
                Reload();
            }
            else Toast.Show("Так назвать нельзя", "Имя занято или зарезервировано");
        }
        Refocus();
    }

    void RenameTab(string t)
    {
        var n = Ask("Переименовать вкладку", "Новое название", t);
        if (n != null)
        {
            if (App.Vault.RenameTab(t, n))
            {
                if (_tab == t) _tab = n.Trim();
                SaveData();
                BuildTabs();
                Reload();
            }
            else Toast.Show("Так назвать нельзя", "Имя занято или зарезервировано");
        }
        Refocus();
    }

    void DeleteTab(string t)
    {
        int n = App.Vault.Data.Items.Count(i => i.Tab == t);
        var r = Modal(() => MessageBox.Show(this, $"Удалить вкладку «{t}» вместе с содержимым ({n} записей)?", "Bookmarks",
            MessageBoxButton.YesNo, MessageBoxImage.Warning));
        if (r == MessageBoxResult.Yes)
        {
            App.Vault.DeleteTab(t);
            if (_tab == t) _tab = "";
            App.Vault.Data.LastTab = _tab;
            SaveData();
            BuildTabs();
            Reload();
        }
        Refocus();
    }

    // ---------- построение списка ----------
    static string PathOf(Item i) => i.Tab + (i.Folder.Length > 0 ? " / " + i.Folder.Replace("/", " / ") : "");

    List<Row> BuildHome()
    {
        var d = App.Vault.Data;
        var rows = new List<Row>();
        void Section(string title, List<Item> list)
        {
            if (list.Count == 0) return;
            rows.Add(new SectionRow { Title = title });
            rows.AddRange(list.Select(i => new ItemRow { Item = i, Where = PathOf(i) }));
        }
        Section("Закреплённые", d.Items.Where(i => i.Pinned)
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
        Section("Часто используемые", d.Items.Where(i => !i.Pinned && i.UseCount > 0)
            .OrderByDescending(i => i.UseCount).ThenByDescending(i => i.LastUsed).Take(d.HomeUsedCount).ToList());
        Section("Недавние", d.Items.Where(i => !i.Pinned && i.LastUsed != null)
            .OrderByDescending(i => i.LastUsed).Take(d.HomeRecentCount).ToList());
        return rows;
    }

    // В строке свёрнутой папки видна одна строка плашек (5-10 штук). Больше не создаём:
    // у папки Google в pass их было 125 - это тысячи элементов и ~0.5 с на каждый переход во вкладку.
    const int InlineMax = 24;

    List<Row> BuildTree()
    {
        var v = App.Vault.Data;
        var rows = new List<Row>();
        void Walk(string parent, int depth)
        {
            foreach (var f in v.Folders.Where(f => f.Tab == _tab && Vault.Parent(f.Path) == parent)
                         .OrderBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase))
            {
                // свёрнутая папка только с заметками: показываем их имена прямо в строке
                List<InlineNote>? inline = null;
                if (f.Collapsed && !v.Folders.Any(x => x.Tab == _tab && Vault.Parent(x.Path) == f.Path))
                {
                    var notes = v.Items.Where(i => i.Tab == _tab && i.Folder == f.Path)
                        .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                    if (notes.Count > 0)
                        inline = notes.Take(InlineMax).Select(n => new InlineNote { Item = n }).ToList();
                }
                rows.Add(new FolderRow { Entry = f, Depth = depth, Count = App.Vault.CountIn(_tab, f.Path), Inline = inline });
                if (!f.Collapsed) Walk(f.Path, depth + 1);
            }
            foreach (var i in v.Items.Where(i => i.Tab == _tab && i.Folder == parent)
                         .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
                rows.Add(new ItemRow { Item = i, Depth = depth });
        }
        Walk("", 0);
        return rows;
    }

    // Поиск по всем вкладкам: записи и папки вместе, лучшие совпадения сверху
    List<Row> BuildSearch(string q)
    {
        var terms = Finder.Terms(q);
        var v = App.Vault.Data;
        var fmap = new Dictionary<(string, string), FolderEntry>();
        foreach (var f in v.Folders) fmap.TryAdd((f.Tab, f.Path), f);
        var found = new List<(int Score, string Sort, Row Row)>();
        foreach (var i in v.Items)
        {
            int s = Finder.ScoreItem(i, terms, fmap);
            if (s > 0) found.Add((s, i.Name, new ItemRow { Item = i, Where = PathOf(i) }));
        }
        foreach (var f in v.Folders)
        {
            int s = Finder.ScoreFolder(f, terms, fmap);
            if (s > 0) found.Add((s, f.Path, new FolderRow { Entry = f, Full = true, Where = f.Tab, Count = App.Vault.CountIn(f.Tab, f.Path) }));
        }
        return found.OrderByDescending(x => x.Score)
                    .ThenBy(x => x.Sort, StringComparer.CurrentCultureIgnoreCase)
                    .Take(200).Select(x => x.Row).ToList();
    }

    void Reload(object? select = null)
    {
        _seen = App.Vault.Version;
        var q = Search.Text.Trim();
        var fresh = q.Length > 0 ? BuildSearch(q) : _tab.Length == 0 ? BuildHome() : BuildTree();
        if (List.ItemsSource != _rows) List.ItemsSource = _rows;
        Patch(fresh);
        var rows = _rows;
        TabsBar.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = q.Length > 0 ? "Ничего не найдено"
            : _tab.Length == 0 ? "Здесь появятся закреплённые, частые и недавние записи"
            : "Здесь пусто";

        Row? sel = select == null ? null : rows.FirstOrDefault(r =>
            r is FolderRow f ? ReferenceEquals(f.Entry, select) : r is ItemRow i && ReferenceEquals(i.Item, select));
        if (sel != null) { List.SelectedItem = sel; List.ScrollIntoView(sel); }
    }

    // Список живёт в одной коллекции: при изменении меняем только отличающийся кусок посередине.
    // Так раскрытие папки не пересоздаёт все строки и не сбрасывает прокрутку - окно не дёргается.
    readonly System.Collections.ObjectModel.ObservableCollection<Row> _rows = new();

    static string Sig(Row r) => r switch
    {
        SectionRow s => "s|" + s.Title,
        FolderRow f => $"f|{f.Entry.Tab}|{f.Entry.Path}|{f.Depth}|{f.Arrow}|{f.Count}|{f.Where}|{f.Full}|" +
                       (f.Inline == null ? "" : string.Join("\u0001", f.Inline.Select(n => n.Item.Id + n.Name + n.Hint))),
        ItemRow i => $"i|{i.Item.Id}|{i.Depth}|{i.Name}|{i.Hint}|{i.Glyph}|{i.Item.Pinned}|{i.Where}",
        _ => ""
    };

    // Ключ снят в момент построения строки: старая строка показывает именно то состояние
    static bool Same(Row a, Row b) =>
        a.GetType() == b.GetType() && a switch
        {
            FolderRow fa => ReferenceEquals(fa.Entry, ((FolderRow)b).Entry),
            ItemRow ia => ReferenceEquals(ia.Item, ((ItemRow)b).Item),
            _ => true
        } && a.Key == b.Key;

    void Patch(List<Row> fresh)
    {
        foreach (var r in fresh) r.Key = Sig(r);
        int n = _rows.Count, m = fresh.Count, p = 0, s = 0;
        while (p < n && p < m && Same(_rows[p], fresh[p])) p++;
        while (s < n - p && s < m - p && Same(_rows[n - 1 - s], fresh[m - 1 - s])) s++;
        bool big = (n - p - s) + (m - p - s) > 30; // смена вкладки, поиск
        if (big) List.ItemsSource = null;          // отвязываем список, чтобы он не перестраивался на каждую вставку
        for (int k = n - s - 1; k >= p; k--) _rows.RemoveAt(k);
        for (int k = p; k < m - s; k++) _rows.Insert(k, fresh[k]);
        if (big) List.ItemsSource = _rows;
    }

    // ---------- мышь ----------
    Row? RowAt(MouseButtonEventArgs e) =>
        e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListBoxItem c
            ? c.DataContext as Row : null;

    // Заметка под курсором внутри строки свёрнутой папки (если есть)
    static Item? InlineAt(object? source)
    {
        var d = source as DependencyObject;
        while (d != null)
        {
            if (d is FrameworkElement fe && fe.DataContext is InlineNote n) return n.Item;
            d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    static bool Ctrl => (Keyboard.Modifiers & ModifierKeys.Control) != 0;

    void OnNameClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ItemRow r) Run(r.Item, Ctrl);
    }

    void OnInlineClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is InlineNote n) Run(n.Item, Ctrl);
    }

    static bool Shift => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    // Клик внутри кнопки (имя записи, плашка заметки): у неё своё действие
    static bool InButton(object? source)
    {
        for (var d = source as DependencyObject; d != null && d is not ListBoxItem;
             d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ButtonBase) return true;
        return false;
    }

    // Выделенные строки в порядке списка (без заголовков секций)
    List<Row> SelectedRows() =>
        List.SelectedItems.OfType<Row>().Where(r => r is ItemRow || r is FolderRow)
            .OrderBy(r => List.Items.IndexOf(r)).ToList();

    // Клик по записи (мимо имени): редактирование. По папке: свернуть/развернуть, в поиске - перейти к ней.
    // С Ctrl/Shift - только выделение, как в проводнике.
    // Выделение мышью делаем сами: строки не фокусируемые, а ListBoxItem без фокуса клик не выделяет.
    // Ctrl+клик - добавить/убрать строку, Shift+клик - диапазон от последней, просто клик - одна строка.
    static object? KeyOf(object? r) => r switch { ItemRow i => i.Item, FolderRow f => f.Entry, _ => null };

    int AnchorIndex()
    {
        if (_anchorKey == null) return -1;
        for (int k = 0; k < List.Items.Count; k++)
            if (ReferenceEquals(KeyOf(List.Items[k]), _anchorKey)) return k;
        return -1;
    }

    void SetAnchor(Row r) { _anchorKey = KeyOf(r); _cursor = List.Items.IndexOf(r); }

    // Выделить диапазон от якоря до строки (как Shift+клик в проводнике)
    void SelectRange(int to)
    {
        int from = AnchorIndex();
        if (from < 0) { from = to; _anchorKey = KeyOf(List.Items[to]); }
        List.SelectedItems.Clear();
        for (int k = Math.Min(from, to); k <= Math.Max(from, to); k++)
            if (List.Items[k] is ItemRow or FolderRow) List.SelectedItems.Add(List.Items[k]);
        _cursor = to;
    }

    // Выделение мышью:
    //   левый клик - одна строка, двойной левый по записи - редактирование,
    //   Shift+левый - диапазон от якоря, Ctrl+левый - добавить/убрать строку,
    //   правый - выделить строку и сделать её якорем (меню - правым по уже выделенной).
    void OnListDown(object sender, MouseButtonEventArgs e)
    {
        if (InlineAt(e.OriginalSource) != null) return;
        var row = RowAt(e);
        if (row is not (ItemRow or FolderRow))
        {
            // клик в пустое место снизу: снимаем выделение, вставка пойдёт в корень вкладки
            if (row == null && !Ctrl && !Shift && !InScrollBar(e.OriginalSource)) { List.SelectedItems.Clear(); _anchorKey = null; }
            return;
        }
        int idx = List.Items.IndexOf(row);
        bool onName = InButton(e.OriginalSource);

        if (Shift)
        {
            SelectRange(idx);
            e.Handled = true; // и по имени тоже: Shift+клик ничего не копирует
        }
        else if (Ctrl && !onName) // Ctrl+клик по имени оставлен для "открыть в браузере"
        {
            if (List.SelectedItems.Contains(row)) List.SelectedItems.Remove(row);
            else List.SelectedItems.Add(row);
            SetAnchor(row);
            e.Handled = true;
        }
        else if (!Ctrl)
        {
            if (!(List.SelectedItems.Count == 1 && List.SelectedItem == row)) List.SelectedItem = row;
            SetAnchor(row);
            // двойной клик по записи (мимо названия) - редактирование
            if (e.ClickCount == 2 && !onName && row is ItemRow dr)
            {
                e.Handled = true;
                Dispatcher.BeginInvoke(new Action(() => OpenEditor(dr.Item)));
            }
        }
    }

    static bool InScrollBar(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ScrollBar) return true;
        return false;
    }

    void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (InlineAt(e.OriginalSource) != null) return; // это клик по заметке внутри папки
        if (Ctrl || Shift || InButton(e.OriginalSource)) return;
        var row = RowAt(e);
        if (row is not FolderRow fr) return; // одиночный клик по записи только выделяет (см. OnListDown)
        if (Search.Text.Trim().Length > 0) { GoToFolder(fr.Entry); return; }
        fr.Entry.Collapsed = !fr.Entry.Collapsed;
        SaveData();
        Reload(fr.Entry);
    }

    void GoToFolder(FolderEntry f)
    {
        _tab = f.Tab;
        App.Vault.Data.LastTab = f.Tab;
        for (var p = Vault.Parent(f.Path); p.Length > 0; p = Vault.Parent(p))
        {
            var pf = App.Vault.FindFolder(f.Tab, p);
            if (pf != null) pf.Collapsed = false;
        }
        f.Collapsed = false;
        SaveData();
        BuildTabs();
        Search.Text = "";
        Reload(f);
        AnimateList();
    }

    void OnListRightDown(object sender, MouseButtonEventArgs e)
    {
        var m = new ContextMenu();
        var inline = InlineAt(e.OriginalSource);
        if (inline != null)
        {
            AddItemMenu(m, inline);
            List.ContextMenu = m;
            return;
        }

        var row = RowAt(e);
        if (row is ItemRow or FolderRow)
        {
            if (Shift) { SelectRange(List.Items.IndexOf(row)); List.ContextMenu = null; e.Handled = true; return; }
            if (Ctrl)
            {
                if (List.SelectedItems.Contains(row)) List.SelectedItems.Remove(row); else List.SelectedItems.Add(row);
                SetAnchor(row); List.ContextMenu = null; e.Handled = true; return;
            }
            if (!List.SelectedItems.Contains(row))
            {
                // первый правый клик только выделяет строку и делает её началом диапазона для Shift
                List.SelectedItem = row;
                SetAnchor(row);
                List.ContextMenu = null;
                e.Handled = true;
                return;
            }
            SetAnchor(row);
        }
        else if (row == null) { List.SelectedItems.Clear(); _anchorKey = null; }
        var sel = SelectedRows();
        if (row != null && sel.Count > 1)
        {
            m.Items.Add(MI($"Копировать ({sel.Count})", () => CopySelected(false)));
            m.Items.Add(MI($"Вырезать ({sel.Count})", () => CopySelected(true)));
            if (_board != null) m.Items.Add(MI("Вставить рядом", () => PasteInto(row)));
            m.Items.Add(MI($"Удалить ({sel.Count})", DeleteSelected));
            List.ContextMenu = m;
            return;
        }
        switch (row)
        {
            case FolderRow fr:
                m.Items.Add(MI("Новая запись здесь", () => OpenEditor(null)));
                m.Items.Add(MI("Новая папка внутри", () => NewFolder(fr.Entry.Path, fr.Entry.Tab)));
                m.Items.Add(MI("Изменить (имя, алиасы)", () => EditFolder(fr)));
                m.Items.Add(MI("Копировать", () => CopyFolder(fr, false)));
                m.Items.Add(MI("Вырезать", () => CopyFolder(fr, true)));
                if (_board != null) m.Items.Add(MI("Вставить сюда", () => PasteInto(fr)));
                m.Items.Add(MI("Удалить папку", () => DeleteFolder(fr)));
                break;
            case ItemRow ir:
                AddItemMenu(m, ir.Item);
                if (_board != null) m.Items.Add(MI("Вставить рядом", () => PasteInto(ir)));
                break;
            default:
                m.Items.Add(MI("Новая запись", () => OpenEditor(null)));
                m.Items.Add(MI("Новая папка", () => NewFolder(null)));
                if (_board != null) m.Items.Add(MI("Вставить", () => PasteInto(null)));
                break;
        }
        List.ContextMenu = m;
    }

    void AddItemMenu(ContextMenu m, Item it)
    {
        m.Items.Add(MI(it.Pinned ? "Открепить" : "Закрепить", () => TogglePin(it)));
        m.Items.Add(MI("Изменить", () => OpenEditor(it)));
        m.Items.Add(MI("Копировать", () => CopyItem(it, false)));
        m.Items.Add(MI("Вырезать", () => CopyItem(it, true)));
        m.Items.Add(MI("Удалить", () => DeleteItem(it)));
    }

    // ---------- клавиатура ----------
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool ctrl = Ctrl;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool noText = Search.SelectionLength == 0; // иначе Ctrl+C/X относятся к тексту в поиске
        switch (e.Key)
        {
            case Key.Escape:
                if (Search.Text.Length > 0) Search.Clear(); else Dismiss();
                e.Handled = true; break;
            case Key.Down: Move(1, shift); e.Handled = true; break;
            case Key.Up: Move(-1, shift); e.Handled = true; break;
            case Key.A when ctrl && Search.Text.Length == 0:
                List.SelectAll(); e.Handled = true; break;
            case Key.N when ctrl && shift: NewFolder(null); e.Handled = true; break;
            case Key.N when ctrl: OpenEditor(null); e.Handled = true; break;
            case Key.C when ctrl && noText && CopySelected(false): e.Handled = true; break;
            case Key.X when ctrl && noText && CopySelected(true): e.Handled = true; break;
            case Key.V when ctrl && _board != null && Search.Text.Length == 0: PasteBoard(); e.Handled = true; break;
            case Key.E when ctrl:
                if (List.SelectedItem is ItemRow ei) OpenEditor(ei.Item);
                else if (List.SelectedItem is FolderRow ef) EditFolder(ef);
                e.Handled = true; break;
            case Key.Delete when !ctrl && SelectedRows().Count > 0
                                 && Search.SelectionLength == 0 && Search.CaretIndex == Search.Text.Length:
                if (SelectedRows().Count > 1) DeleteSelected();
                else if (List.SelectedItem is ItemRow si) DeleteItem(si.Item);
                else if (List.SelectedItem is FolderRow sf) DeleteFolder(sf);
                e.Handled = true; break;
            case Key.Delete when ctrl:
                if (SelectedRows().Count > 1) DeleteSelected();
                else if (List.SelectedItem is ItemRow di) DeleteItem(di.Item);
                else if (List.SelectedItem is FolderRow df) DeleteFolder(df);
                e.Handled = true; break;
        }
        base.OnPreviewKeyDown(e);
    }

    void Move(int d, bool extend = false)
    {
        int n = List.Items.Count;
        if (n == 0) return;
        int i = _cursor >= 0 && _cursor < n && List.SelectedItems.Contains(List.Items[_cursor]) ? _cursor : List.SelectedIndex;
        do { i += d; } while (i >= 0 && i < n && List.Items[i] is SectionRow);
        if (i < 0 || i >= n) return;
        if (extend)
        {
            if (AnchorIndex() < 0 || List.SelectedItems.Count == 0) _anchorKey = KeyOf(List.Items[Math.Max(List.SelectedIndex, 0)]);
            SelectRange(i);
        }
        else
        {
            List.SelectedIndex = i;
            _anchorKey = KeyOf(List.Items[i]);
        }
        _cursor = i;
        List.ScrollIntoView(List.Items[i]);
    }

    void OnNewItem(object sender, RoutedEventArgs e) => OpenEditor(null);
    void OnNewFolder(object sender, RoutedEventArgs e) => NewFolder(null);

    // ---------- выполнение записи ----------
    void Run(Item it, bool ctrl)
    {
        try
        {
            if (it.Type == ItemType.Link)
            {
                var url = it.Fields[0].Value.Trim();
                if (ctrl)
                {
                    if (!url.Contains("://") && !url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
                    Start(url, null);
                }
                else
                {
                    ClipboardUtil.CopyText(url);
                    Toast.Show("Ссылка скопирована", "Ctrl+клик - открыть в браузере");
                }
                Used(it);
                Dismiss();
                return;
            }
            if (it.Type == ItemType.Launch)
            {
                Start(Environment.ExpandEnvironmentVariables(it.Fields[0].Value), it.Fields.Count > 1 ? it.Fields[1].Value : null);
                Used(it);
                Dismiss();
                return;
            }

            // Text / Secret / Set -> в буфер; группа значений копируется по очереди, чтобы лечь в историю Win+V
            if (it.Fields.Any(f => f.Secret) && !Modal(() => App.EnsureUnlocked(this))) { Reload(); Refocus(); return; }
            var values = it.Fields.Where(f => f.Value.Length > 0)
                .Select(f => (string.IsNullOrWhiteSpace(f.Label) ? it.Name : f.Label, App.Vault.Reveal(f)))
                .ToList();
            if (values.Count == 0) return;
            Used(it);
            Dismiss();
            _ = ClipboardUtil.CopyAsync(values, App.Vault.Data.ClipboardGapMs);
        }
        catch (Exception ex)
        {
            Dismiss();
            Toast.Show("Не получилось", ex.Message);
        }
    }

    void Used(Item it)
    {
        App.Vault.MarkUsed(it);
        SaveData();
    }

    static void Start(string target, string? args)
    {
        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
        Process.Start(psi);
    }

    // ---------- записи ----------
    string ContextFolder() => List.SelectedItem switch
    {
        FolderRow f when f.Entry.Tab == _tab => f.Entry.Path,
        ItemRow i when i.Item.Tab == _tab => i.Item.Folder,
        _ => ""
    };

    void OpenEditor(Item? existing)
    {
        if (existing != null && existing.Fields.Any(f => f.Secret) && !Modal(() => App.EnsureUnlocked(this))) { Reload(); return; }

        var dlg = new EditWindow(App.Vault, existing, NewItemTab, ContextFolder()) { Owner = this };
        if (Modal(() => dlg.ShowDialog()) == true)
        {
            var items = App.Vault.Data.Items;
            if (existing == null) items.Add(dlg.Result);
            else
            {
                int idx = items.IndexOf(existing);
                if (idx >= 0) items[idx] = dlg.Result; else items.Add(dlg.Result);
            }
            App.Vault.EnsureFolder(dlg.Result.Tab, dlg.Result.Folder);

            if (dlg.Result.Tab != _tab) { _tab = dlg.Result.Tab; BuildTabs(); }
            App.Vault.Data.LastTab = _tab;
            SaveData();
            Reload(dlg.Result);
        }
        Refocus();
    }

    void DeleteItem(Item it)
    {
        var r = Modal(() => MessageBox.Show(this, $"Удалить «{it.Name}»?", "Bookmarks", MessageBoxButton.YesNo, MessageBoxImage.Question));
        if (r == MessageBoxResult.Yes)
        {
            App.Vault.Data.Items.Remove(it);
            _board?.Items.Remove(it);
            SaveData();
            Reload();
        }
        Refocus();
    }

    void DeleteSelected()
    {
        var sel = SelectedRows();
        var items = sel.OfType<ItemRow>().Select(r => r.Item).ToList();
        var folders = sel.OfType<FolderRow>().Select(r => r.Entry).ToList();
        if (items.Count + folders.Count == 0) return;
        var what = folders.Count == 0 ? $"записи ({items.Count})" : $"записи ({items.Count}) и папки ({folders.Count}) вместе с содержимым";
        var r = Modal(() => MessageBox.Show(this, $"Удалить {what}?", "Bookmarks", MessageBoxButton.YesNo, MessageBoxImage.Warning));
        if (r == MessageBoxResult.Yes)
        {
            foreach (var it in items) { App.Vault.Data.Items.Remove(it); _board?.Items.Remove(it); }
            foreach (var f in folders) App.Vault.DeleteFolder(f.Tab, f.Path);
            SaveData();
            Reload();
        }
        Refocus();
    }

    void TogglePin(Item it)
    {
        it.Pinned = !it.Pinned;
        SaveData();
        Reload(it);
    }

    // ---------- копирование / вырезание / вставка ----------
    // Копирует все выделенные записи и папки разом (Ctrl/Shift+клик, Shift+стрелки, Ctrl+A)
    bool CopySelected(bool cut)
    {
        var sel = SelectedRows();
        if (sel.Count == 0) return false;
        var folders = sel.OfType<FolderRow>().Select(r => r.Entry).ToList();
        // вложенные папки и записи внутри выделенных папок и так поедут вместе с родителем
        folders = folders.Where(f => !folders.Any(p => p != f && p.Tab == f.Tab && f.Path.StartsWith(p.Path + "/"))).ToList();
        bool InSelectedFolder(Item i) => folders.Any(f => f.Tab == i.Tab && (i.Folder == f.Path || i.Folder.StartsWith(f.Path + "/")));
        var items = sel.OfType<ItemRow>().Select(r => r.Item).Where(i => !InSelectedFolder(i)).ToList();
        _board = new Board(cut, items, folders);

        int n = items.Count + folders.Count;
        var title = n == 1 ? (cut ? "Вырезано" : "Скопировано") : (cut ? $"Вырезано: {n}" : $"Скопировано: {n}");
        var names = items.Select(i => i.Name).Concat(folders.Select(f => Vault.NameOf(f.Path))).ToList();
        Toast.Show(title, string.Join(", ", names.Take(4)) + (names.Count > 4 ? "..." : ""));
        return true;
    }

    void CopyItem(Item it, bool cut)
    {
        _board = new Board(cut, new List<Item> { it }, new List<FolderEntry>());
        Toast.Show(cut ? "Вырезано" : "Скопировано", it.Name);
    }

    void CopyFolder(FolderRow fr, bool cut)
    {
        _board = new Board(cut, new List<Item>(), new List<FolderEntry> { fr.Entry });
        Toast.Show(cut ? "Папка вырезана" : "Папка скопирована", Vault.NameOf(fr.Entry.Path));
    }

    void PasteBoard() => PasteInto(List.SelectedItem as Row);

    // target: папка - внутрь неё, запись - рядом с ней, null - в корень открытой вкладки
    void PasteInto(Row? target)
    {
        if (_board == null) return;
        string tab, folder;
        switch (target)
        {
            case FolderRow f: tab = f.Entry.Tab; folder = f.Entry.Path; break;
            case ItemRow i: tab = i.Item.Tab; folder = i.Item.Folder; break;
            default:
                if (_tab.Length == 0) { Toast.Show("Открой вкладку", "Вставлять можно во вкладку или в папку"); return; }
                tab = _tab; folder = ""; break;
        }

        object? select = null;
        int done = 0;
        var errors = new List<string>();
        foreach (var f in _board.Folders)
        {
            if (!App.Vault.Data.Folders.Contains(f)) { errors.Add("папка уже удалена"); continue; }
            var np = App.Vault.PasteFolder(f.Tab, f.Path, _board.Cut, tab, folder, out var err);
            if (np == null) { errors.Add(err); continue; }
            select ??= App.Vault.FindFolder(tab, np);
            done++;
        }
        foreach (var it in _board.Items)
        {
            if (!App.Vault.Data.Items.Contains(it)) { errors.Add("запись уже удалена"); continue; }
            var pasted = App.Vault.PasteItem(it, _board.Cut, tab, folder);
            select ??= pasted;
            done++;
        }
        if (_board.Cut) _board = null;
        if (done == 0) { Toast.Show("Не получилось", string.Join(", ", errors.Distinct())); return; }
        if (tab != _tab) { _tab = tab; BuildTabs(); }
        SaveData();
        Reload(select);
        Toast.Show(done == 1 ? "Вставлено" : $"Вставлено: {done}",
            errors.Count > 0 ? "Пропущено: " + string.Join(", ", errors.Distinct()) : null);
    }

    // ---------- папки ----------
    void NewFolder(string? parent, string? tab = null)
    {
        tab ??= _tab;
        if (tab.Length == 0) { Toast.Show("Открой вкладку", "Папки создаются внутри вкладок, не на главной"); return; }
        parent ??= ContextFolder();
        var name = Ask("Новая папка", parent.Length > 0 ? $"Внутри: {parent}  (вложенность через /)" : "В корне вкладки  (вложенность через /)", "");
        if (name != null)
        {
            var path = Vault.Normalize(parent.Length > 0 ? parent + "/" + name : name);
            if (path.Length > 0)
            {
                App.Vault.EnsureFolder(tab, path);
                SaveData();
                Reload(App.Vault.FindFolder(tab, path));
            }
        }
        Refocus();
    }

    void EditFolder(FolderRow fr)
    {
        var cur = Vault.NameOf(fr.Entry.Path);
        var dlg = new FolderEditWindow(cur, fr.Entry.Aliases, fr.Entry.AutoAliases) { Owner = this };
        if (Modal(() => dlg.ShowDialog()) == true)
        {
            if (dlg.NewName != cur && !App.Vault.RenameFolder(fr.Entry.Tab, fr.Entry.Path, dlg.NewName))
                Toast.Show("Такая папка уже есть");
            else
            {
                fr.Entry.Aliases = dlg.Aliases;
                fr.Entry.AutoAliases = dlg.AutoAliases;
                SaveData();
                Reload(fr.Entry);
            }
        }
        Refocus();
    }

    void DeleteFolder(FolderRow fr)
    {
        var r = Modal(() => MessageBox.Show(this,
            $"Удалить папку «{Vault.NameOf(fr.Entry.Path)}» вместе с содержимым ({fr.Count} записей)?",
            "Bookmarks", MessageBoxButton.YesNo, MessageBoxImage.Warning));
        if (r == MessageBoxResult.Yes)
        {
            App.Vault.DeleteFolder(fr.Entry.Tab, fr.Entry.Path);
            SaveData();
            Reload();
        }
        Refocus();
    }

    // ---------- меню "..." ----------
    void OnMenu(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        if (!_window) m.Items.Add(MI("Открыть как окно", () => App.Instance.OpenAsWindow()));
        m.Items.Add(MI("Импорт паролей из Google (CSV)...", ImportGoogle));
        m.Items.Add(MI("Экспорт для нейросети...", ExportAliases));
        m.Items.Add(MI("Импорт алиасов...", ImportAliases));
        m.Items.Add(MI("Сменить мастер-пароль...", ChangeMaster));
        m.Items.Add(MI("Открыть папку с данными", () => Process.Start("explorer.exe", Vault.DataDir)));
        m.IsOpen = true;
    }

    void ExportAliases()
    {
        var dlg = new ExportWindow(App.Vault) { Owner = this };
        Modal(() => dlg.ShowDialog());
        Refocus();
    }

    void ImportAliases()
    {
        var open = new OpenFileDialog
        {
            Title = "Ответ нейросети (JSON)",
            Filter = "JSON и текст|*.json;*.txt|Все файлы|*.*",
            Multiselect = true
        };
        if (Modal(() => open.ShowDialog(this)) != true) { Refocus(); return; }
        try
        {
            var plan = AliasIO.Parse(open.FileNames.Select(File.ReadAllText).ToList(), App.Vault);
            if (plan.Updates.Count == 0)
                Toast.Show("Нечего применять", $"Неизвестных id: {plan.Unknown}, некорректных: {plan.Dropped}");
            else
            {
                var info = new InfoWindow("Импорт алиасов", plan.Summary(), "Применить") { Owner = this };
                if (Modal(() => info.ShowDialog()) == true)
                {
                    plan.Apply();
                    SaveData();
                    Reload();
                    Toast.Show("Алиасы применены", $"{plan.AliasCount} алиасов для {plan.Updates.Count} элементов");
                }
            }
        }
        catch (Exception ex) { Toast.Show("Не удалось прочитать файл", ex.Message); }
        Refocus();
    }

    // Пароли из Google: name -> название, url -> описание, username + password -> набор значений
    void ImportGoogle()
    {
        var open = new OpenFileDialog { Title = "CSV с паролями из Google", Filter = "CSV|*.csv|Все файлы|*.*" };
        if (Modal(() => open.ShowDialog(this)) != true) { Refocus(); return; }
        try
        {
            var (entries, skipped) = GoogleImport.Read(File.ReadAllText(open.FileName));
            if (entries.Count == 0) { Toast.Show("Нечего импортировать", $"Пустых строк: {skipped}"); Refocus(); return; }

            const string folder = "Google";
            var tab = NewItemTab;
            var have = new HashSet<string>(App.Vault.Data.Items
                .Where(i => i.Tab == tab && i.Folder == folder)
                .Select(i => i.Name + "\0" + (i.Fields.FirstOrDefault(f => !f.Secret)?.Value ?? "")));
            var fresh = entries.Where(x => !have.Contains(x.Name + "\0" + x.User)).ToList();

            var text = $"Найдено записей: {entries.Count}\nБудет добавлено: {fresh.Count}\nУже есть (пропуск): {entries.Count - fresh.Count}\nПустых строк: {skipped}\n\n" +
                       $"Куда: {tab} / {folder}\n\nname станет названием, url описанием, username и password группой значений (пароль скрыт). Колонка note игнорируется.";
            var info = new InfoWindow("Импорт паролей из Google", text, "Импортировать") { Owner = this };
            if (fresh.Count > 0 && Modal(() => info.ShowDialog()) == true)
            {
                if (!Modal(() => App.EnsureUnlocked(this))) { Refocus(); return; }
                foreach (var x in fresh)
                {
                    var fields = new List<Field>();
                    if (x.User.Length > 0) fields.Add(new Field { Label = "login", Value = x.User });
                    if (x.Pass.Length > 0) fields.Add(new Field { Label = "password", Value = App.Vault.Seal(x.Pass), Secret = true });
                    App.Vault.Data.Items.Add(new Item { Name = x.Name, Description = x.Url, Tab = tab, Folder = folder, Type = ItemType.Set, Fields = fields });
                }
                App.Vault.EnsureFolder(tab, folder);
                if (_tab.Length > 0 && _tab != tab) { _tab = tab; BuildTabs(); }
                SaveData();
                Reload();
                Toast.Show("Импорт готов", $"Добавлено: {fresh.Count}");

                var del = Modal(() => MessageBox.Show(this,
                    "Файл CSV хранит пароли открытым текстом. Удалить его с диска?", "Bookmarks",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No));
                if (del == MessageBoxResult.Yes) File.Delete(open.FileName);
            }
            else if (fresh.Count == 0) Toast.Show("Все записи уже есть");
        }
        catch (Exception ex) { Toast.Show("Не удалось импортировать", ex.Message); }
        Refocus();
    }

    void ChangeMaster()
    {
        if (!App.Vault.HasMaster) { Toast.Show("Мастер-пароля ещё нет", "Он создаётся при первом секрете"); return; }
        var dlg = new ChangePasswordWindow(App.Vault) { Owner = this };
        if (Modal(() => dlg.ShowDialog()) == true) Toast.Show("Мастер-пароль изменён", "Копия старого файла: vault.json.bak");
        Refocus();
    }
}
