using System;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace Bookmarks;

public partial class App : Application
{
    public static Vault Vault { get; private set; } = null!;
    public static App Instance => (App)Current;

    // Хоткей: поменяй здесь. Коды клавиш: https://learn.microsoft.com/windows/win32/inputdev/virtual-key-codes
    const uint OpenVk = 0x44; // D -> Ctrl+Alt+D открыть список

    Mutex? _mutex;
    HotkeyHost? _hotkeys;
    System.Windows.Forms.NotifyIcon? _tray;
    MainWindow _main = null!;
    MainWindow? _win; // обычное окно (режим "как окно")

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _mutex = new Mutex(true, "Bookmarks.SingleInstance", out bool first);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Bookmarks.Show");
        var ack = new EventWaitHandle(false, EventResetMode.AutoReset, "Bookmarks.Ack");
        if (!first)
        {
            // Просим уже запущенную копию открыться. Нет ответа = там старая версия.
            show.Set();
            if (!ack.WaitOne(1500))
                MessageBox.Show("Bookmarks уже запущен (значок в трее), похоже, это старая версия.\nЗакрой её через трей (Выход) и запусти заново.", "Bookmarks");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) => { Toast.Show("Ошибка", ex.Exception.Message); ex.Handled = true; };

        Vault = new Vault();
        _main = new MainWindow();
        new Thread(() =>
        {
            while (show.WaitOne()) { ack.Set(); Dispatcher.BeginInvoke(new Action(() => _main.Popup())); }
        }) { IsBackground = true }.Start();

        // Блокировка Windows или сон: сразу забываем ключ от секретов
        SystemEvents.SessionSwitch += (_, ev) => { if (ev.Reason == SessionSwitchReason.SessionLock) Vault.Lock(); };
        SystemEvents.PowerModeChanged += (_, ev) => { if (ev.Mode == PowerModes.Suspend) Vault.Lock(); };

        _hotkeys = new HotkeyHost();
        ClipboardUtil.Owner = _hotkeys.Handle;
        bool ok = _hotkeys.Register(HotkeyHost.Ctrl | HotkeyHost.Alt, OpenVk, () => _main.Toggle());

        BuildTray();
        if (!ok) Toast.Show("Хоткей занят другой программой", "Поменяй OpenVk в App.xaml.cs");
        else Toast.Show("Bookmarks запущен", "Ctrl+Alt+D - открыть");
    }

    void BuildTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => _main.Popup());
        menu.Items.Add("Открыть как окно", null, (_, _) => OpenAsWindow());
        var auto = new System.Windows.Forms.ToolStripMenuItem("Запускать с Windows") { Checked = AutoStart };
        auto.Click += (_, _) => { AutoStart = !AutoStart; auto.Checked = AutoStart; };
        menu.Items.Add(auto);
        menu.Items.Add("Заблокировать секреты", null, (_, _) => { Vault.Lock(); Toast.Show("Секреты заблокированы"); });
        menu.Items.Add("Выход", null, (_, _) => Shutdown());

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = LoadIcon(), Text = "Bookmarks", Visible = true, ContextMenuStrip = menu
        };
        _tray.MouseClick += (_, ev) => { if (ev.Button == System.Windows.Forms.MouseButtons.Left) _main.Popup(); };
    }

    // Иконка из ресурсов (app.ico), в трее берём размер под текущий DPI
    static System.Drawing.Icon LoadIcon()
    {
        var res = GetResourceStream(new Uri("pack://application:,,,/app.ico"));
        if (res == null) return System.Drawing.SystemIcons.Application;
        using var s = res.Stream;
        return new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
    }

    // Обычное окно: сворачивается, живёт в Alt+Tab и не закрывается при потере фокуса
    public void OpenAsWindow()
    {
        if (_win != null)
        {
            if (_win.WindowState == WindowState.Minimized) _win.WindowState = WindowState.Normal;
            _win.Activate();
            return;
        }
        _main.Hide();
        _win = new MainWindow(true);
        _win.Closed += (_, _) => _win = null;
        _win.Show();
        _win.Activate();
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static bool AutoStart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Bookmarks") != null; }
        set
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true)!;
            if (value) k.SetValue("Bookmarks", $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue("Bookmarks", false);
        }
    }

    // Спрашивает мастер-пароль, если ключ ещё не в памяти (или истёк)
    public static bool EnsureUnlocked(Window? owner)
    {
        if (Vault.IsUnlocked) return true;
        var dlg = new PasswordWindow(Vault);
        if (owner != null && owner.IsVisible) dlg.Owner = owner;
        return dlg.ShowDialog() == true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hotkeys?.Dispose();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Vault?.Lock();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
