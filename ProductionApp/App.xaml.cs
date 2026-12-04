using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System;
using System.Windows;


namespace ProductionApp
{
    public partial class App : Application
    {
        private const string DefaultConnectionString =
            @"Server=(localdb)\mssqllocaldb;Database=ProductionDB;Trusted_Connection=True;TrustServerCertificate=True;";

        private static DbContextOptions<AppDbContext>? _options;

        // Увеличенный таймаут: запуск остановленного экземпляра LocalDB при первом
        // подключении может занимать больше стандартных 30 секунд.
        private const int CommandTimeoutSeconds = 120;

        // Строка подключения по умолчанию (LocalDB). При наличии appsettings.json
        // берётся значение из ConnectionStrings:DefaultConnection, иначе — константа выше.
        public static string ConnectionString
        {
            get
            {
                try
                {
                    var builder = new ConfigurationBuilder()
                        .SetBasePath(AppContext.BaseDirectory)
                        .AddJsonFile("appsettings.json", optional: true);

                    IConfiguration config = builder.Build();
                    return config.GetConnectionString("DefaultConnection") ?? DefaultConnectionString;
                }
                catch
                {
                    return DefaultConnectionString;
                }
            }
        }

        // LocalDB — «ленивый» сервер: если экземпляр остановлен, первое подключение
        // может занять 20–30 секунд и сорваться по таймауту. Принудительно поднимаем
        // его через sqllocaldb перед повторными попытками подключения.
        public static void StartLocalDbInstance()
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "sqllocaldb",
                    Arguments = "start \"MSSQLLocalDB\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var process = System.Diagnostics.Process.Start(psi);
                process?.WaitForExit(15000);
            }
            catch
            {
                // sqllocaldb отсутствует в PATH — пропускаем, EF сам попробует переподключиться
            }
        }

        // Единая точка создания контекста БД для всех окон.
        // Контекст создаётся через DbContextOptions, новое соединение вручную нигде не открывается.
        public static AppDbContext GetDbContext()
        {
            _options ??= new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(ConnectionString, sql => sql.CommandTimeout(CommandTimeoutSeconds))
                .Options;

            return new AppDbContext(_options);
        }
    }
}
