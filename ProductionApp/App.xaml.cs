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

        // Единая точка создания контекста БД для всех окон.
        // Контекст создаётся через DbContextOptions, новое соединение вручную нигде не открывается.
        public static AppDbContext GetDbContext()
        {
            _options ??= new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(ConnectionString)
                .Options;

            return new AppDbContext(_options);
        }
    }
}
