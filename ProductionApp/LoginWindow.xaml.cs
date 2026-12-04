using Microsoft.EntityFrameworkCore;
using ProductionApp.Models;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace ProductionApp
{
    public partial class LoginWindow : Window
    {
        // Защита от повторного нажатия «Войти», пока идёт проверка
        private bool _isBusy;

        public LoginWindow()
        {
            InitializeComponent();
        }

        private async void PasswordBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                await TryLoginAsync();
            }
        }

        private async void Login_Click(object sender, RoutedEventArgs e)
        {
            await TryLoginAsync();
        }

        private async Task TryLoginAsync()
        {
            if (_isBusy)
            {
                return; // предыдущая попытка ещё выполняется
            }

            _isBusy = true;
            LoginStatus.Text = "";

            string login = LoginBox.Text.Trim();
            string password = PasswordBox.Password;

            if (login.Length == 0 || password.Length == 0)
            {
                LoginStatus.Text = "Введите логин и пароль.";
                _isBusy = false;
                return;
            }

            // Блокируем кнопку, чтобы было видно, что идёт подключение,
            // а не зависание интерфейса.
            if (LoginButton != null)
            {
                LoginButton.IsEnabled = false;
            }
            LoginStatus.Text = "Подключение к базе...";

            try
            {
                // Вся работа с базой — в фоновом потоке: UI-поток не блокируется,
                // приложение не «зависает» даже при медленном старте LocalDB.
                var user = await Task.Run(() => Authenticate(login, password));

                if (user == null)
                {
                    LoginStatus.Text = "Неверный логин или пароль.";
                }
                else
                {
                    UserSession.Current = user;
                    var main = new MainWindow();
                    Application.Current.MainWindow = main;
                    main.Show();
                    Close();
                }
            }
            catch (Exception exception)
            {
                var lastError = exception.GetBaseException();
                LoginStatus.Text = "Не удалось подключиться к базе. " +
                                   (lastError?.Message ?? "неизвестная ошибка");
            }
            finally
            {
                if (LoginButton != null)
                {
                    LoginButton.IsEnabled = true;
                }
                _isBusy = false;
            }
        }

        // Выполняется в фоновом потоке (Task.Run) — можно использовать *.Result / GetResult.
        private static User? Authenticate(string login, string password)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var db = App.GetDbContext();

                    // Сначала гарантированно готовим базу (миграции + сид admin/admin123),
                    // иначе таблицы Users может просто не существовать.
                    DatabaseStartup.InitializeAsync(db).GetAwaiter().GetResult();

                    // Запрос выполняется на стороне SQL Server (LocalDB): сверяем логин,
                    // а проверку пароля делаем уже для найденного пользователя в памяти.
                    var account = db.Users
                        .AsNoTracking()
                        .Where(u => u.Username == login)
                        .Select(u => new { u.Id, u.PasswordHash })
                        .FirstOrDefault();

                    if (account == null)
                    {
                        return null;
                    }

                    bool passwordOk = DatabaseStartup.VerifyPassword(account.PasswordHash, password)
                                      || DatabaseStartup.VerifyLegacyHash(db, account.Id, account.PasswordHash, password);

                    if (!passwordOk)
                    {
                        return null;
                    }

                    return db.Users
                        .Include(u => u.Role)
                        .AsNoTracking()
                        .First(u => u.Username == login);
                }
                catch (Exception exception) when (attempt < 2 && IsTransient(exception))
                {
                    // LocalDB запускается несколько секунд: при переходящей ошибке
                    // принудительно поднимаем экземпляр и повторяем попытку.
                    App.StartLocalDbInstance();
                    System.Threading.Thread.Sleep(1500 * (attempt + 1));
                }
            }

            // Последняя попытка пробрасывает исключение наружу — текст ошибки
            // пользователь увидит в статусе окна входа.
            throw new InvalidOperationException(
                "Не удалось подключиться к LocalDB. Убедитесь, что установлен компонент SQL Server LocalDB.");
        }

        // Признак «переходящей» ошибки подключения к LocalDB (инстанс ещё стартует)
        private static bool IsTransient(Exception exception)
        {
            return exception is Microsoft.Data.SqlClient.SqlException
                || exception is DbUpdateException
                || exception.Message.Contains("connection", StringComparison.OrdinalIgnoreCase)
                || exception.Message.Contains("localdb", StringComparison.OrdinalIgnoreCase);
        }
    }
}
