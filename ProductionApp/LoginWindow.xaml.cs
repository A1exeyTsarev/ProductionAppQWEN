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

        private void Login_Click(object sender, RoutedEventArgs e)
        {
            LoginStatus.Text = "";
            string login = LoginBox.Text.Trim();
            string password = PasswordBox.Password;

            if (login.Length == 0 || password.Length == 0)
            {
                LoginStatus.Text = "Введите логин и пароль.";
                return;
            }

            Exception? lastError = null;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var db = App.GetDbContext();

                    // Сначала гарантированно готовим базу (миграции + сид admin/admin123),
                    // иначе таблицы Users может просто не существовать.
                    DatabaseStartup.InitializeAsync(db).GetAwaiter().GetResult();

                    // Запрос выполняется на стороне SQL Server (LocalDB): сверяем логин,
                    // а расшифровку пароля делаем уже для найденного пользователя в памяти.
                    var stored = db.Users
                        .AsNoTracking()
                        .Where(u => u.Username == login)
                        .Select(u => new { u.PasswordHash })
                        .FirstOrDefault();

                    if (stored == null || !DatabaseStartup.VerifyPassword(stored.PasswordHash, password))
                    {
                        LoginStatus.Text = "Неверный логин или пароль.";
                        return;
                    }

                    var user = db.Users
                        .Include(u => u.Role)
                        .AsNoTracking()
                        .First(u => u.Username == login);

                    UserSession.Current = user;
                    var main = new MainWindow();
                    Application.Current.MainWindow = main;
                    main.Show();
                    Close();
                    return;
                }
                catch (Exception exception)
                {
                    lastError = exception.GetBaseException();

                    // LocalDB запускается несколько секунд: при первой ошибке
                    // принудительно поднимаем экземпляр и повторяем попытку.
                    App.StartLocalDbInstance();
                }
            }

            LoginStatus.Text = "Не удалось подключиться к базе. " +
                               (lastError?.Message ?? "неизвестная ошибка");
        }
    }
}
