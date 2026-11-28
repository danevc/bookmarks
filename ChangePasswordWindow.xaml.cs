using System;
using System.Windows;

namespace Bookmarks;

public partial class ChangePasswordWindow : Window
{
    readonly Vault _vault;

    public ChangePasswordWindow(Vault vault)
    {
        InitializeComponent();
        _vault = vault;
        Loaded += (_, _) => { Activate(); OldPw.Focus(); };
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        if (NewPw.Password.Length < 4) { Error.Text = "Новый пароль: минимум 4 символа."; return; }
        if (NewPw.Password != NewPw2.Password) { Error.Text = "Новые пароли не совпадают."; return; }
        try
        {
            if (!_vault.ChangeMaster(OldPw.Password, NewPw.Password))
            {
                Error.Text = "Старый пароль неверный.";
                OldPw.Clear();
                return;
            }
            DialogResult = true;
        }
        catch (Exception ex) { Error.Text = "Не получилось, данные не тронуты: " + ex.Message; }
    }
}
