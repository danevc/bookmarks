using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Bookmarks;

public partial class PasswordWindow : Window
{
    readonly Vault _vault;
    readonly bool _create;
    readonly DispatcherTimer _auto = new() { Interval = TimeSpan.FromMilliseconds(300) };
    int _attempt;

    public PasswordWindow(Vault vault)
    {
        InitializeComponent();
        _vault = vault;
        _create = !vault.HasMaster;
        if (_create)
        {
            HeadText.Text = "Создай мастер-пароль";
            HintText.Text = "Им шифруются секреты (AES-256). Восстановить его нельзя: забудешь - секреты придётся ввести заново.";
            Pw2.Visibility = Visibility.Visible;
            Ok.Content = "Создать";
        }
        else
        {
            HeadText.Text = "Разблокировать секреты";
            HintText.Text = $"Пароль спросим один раз. Дальше ключ живёт в памяти, пока ты пользуешься (сброс через {vault.Data.LockMinutes} мин без использования).";
        }
        if (!_create)
        {
            Forgot.Visibility = Visibility.Visible;
            // Верный пароль открывает сразу, без кнопки. Проверяем после паузы в наборе, в фоне.
            Pw.PasswordChanged += (_, _) => { _auto.Stop(); if (Pw.Password.Length >= 4) _auto.Start(); };
            _auto.Tick += async (_, _) =>
            {
                _auto.Stop();
                var pw = Pw.Password;
                int id = ++_attempt;
                var key = await Task.Run(() => _vault.Verify(pw));
                if (key != null && id == _attempt && IsVisible && Pw.Password == pw)
                {
                    _vault.Accept(key);
                    DialogResult = true;
                }
            };
            Closed += (_, _) => _auto.Stop();
        }
        Loaded += (_, _) => { Activate(); Pw.Focus(); };
    }

    void OnForgot(object sender, RoutedEventArgs e)
    {
        var (fields, items) = _vault.SecretStats();
        var r = MessageBox.Show(this,
            $"Будут безвозвратно удалены все секретные значения ({fields} в {items} записях). Названия, ссылки, папки и обычные тексты останутся. Копия файла: vault.json.bak. Продолжить?",
            "Bookmarks", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return;
        _vault.ResetSecrets();
        Toast.Show("Секреты сброшены", "Новый мастер-пароль создастся при следующем секрете");
        DialogResult = false;
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        if (_create)
        {
            if (Pw.Password.Length < 4) { Error.Text = "Минимум 4 символа."; return; }
            if (Pw.Password != Pw2.Password) { Error.Text = "Пароли не совпадают."; return; }
            _vault.SetupMaster(Pw.Password);
        }
        else if (!_vault.TryUnlock(Pw.Password))
        {
            Error.Text = "Неверный пароль.";
            Pw.Clear();
            return;
        }
        DialogResult = true;
    }
}
