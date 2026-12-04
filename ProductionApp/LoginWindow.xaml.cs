using Microsoft.EntityFrameworkCore;
using ProductionApp.Models;
using System;
using System.Windows;
using System.Windows.Input;

namespace ProductionApp
{
    public partial class LoginWindow : Window
    {
        public LoginWindow()
        {
            InitializeComponent();
        }

        private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Login_Click(sender, e);
            }
        }

        private async void Login_Click(object sender, RoutedEventArgs e)
        {
            LoginStatus.Text = "";
            string login = LoginBox.Text.Trim();
            string password = PasswordBox.Password;

            if (login.Length == 0 || password.Length == 0)
            {
                LoginStatus.Text = "Введите логин и пароль.";
                return;
            }

            try
            {
                using var db = App.GetDbContext();
                await DatabaseStartup.InitializeAsync(db);

                var user = db.Users
                    .Include(u => u.Role)
                    .AsNoTracking()
                    .FirstOrDefault(u => u.Username == login &&
                                         DatabaseStartup.VerifyPassword(u.PasswordHash, password));

                if (user == null)
                {
                    LoginStatus.Text = "Неверный логин или пароль.";
                    return;
                }

                UserSession.Current = user;
                var main = new MainWindow();
                Application.Current.MainWindow = main;
                main.Show();
                Close();
            }
            catch (Exception exception)
            {
                LoginStatus.Text = "Не удалось подключиться к базе. " +
                                   exception.GetBaseException().Message;
            }
        }
    }
}
