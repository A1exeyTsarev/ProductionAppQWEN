using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ProductionApp.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace ProductionApp
{
    internal static class DatabaseStartup
    {
        public static async Task InitializeAsync(AppDbContext db)
        {
            var settings = new SqlConnectionStringBuilder(db.Database.GetConnectionString());
            if (!settings.DataSource.Equals(@"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase)
                || !settings.InitialCatalog.Equals("ProductionDB", StringComparison.OrdinalIgnoreCase)
                || settings.AttachDBFilename.Length > 0)
            {
                await db.Database.MigrateAsync();
                await SeedAsync(db);
                return;
            }

            settings.InitialCatalog = "master";
            settings.Pooling = false;
            await using var master = new SqlConnection(settings.ConnectionString);
            await master.OpenAsync();
            using var command = master.CreateCommand();
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = N'ProductionApp.DatabaseStartup',
                    @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 15000;
                SELECT @result;
                """;
            if (await command.ExecuteScalarAsync() is not int lockResult || lockResult < 0)
            {
                throw new InvalidOperationException("Базу сейчас подготавливает другой экземпляр приложения.");
            }

            await AttachExistingFilesAsync(master);
            await db.Database.MigrateAsync();
            await SeedAsync(db);
        }

        // === Сид данных: роли + админ по умолчанию ===
        private static async Task SeedAsync(AppDbContext db)
        {
            // Разрешены только две роли: Администратор и Инженер.
            var adminName = "Администратор";
            var engineerName = "Инженер";
            var existingRoles = await db.Roles.ToListAsync();

            Role GetOrCreateRole(string name)
            {
                var role = existingRoles.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (role == null)
                {
                    role = new Role { Name = name };
                    db.Roles.Add(role);
                    existingRoles.Add(role);
                }
                return role;
            }

            var adminRoleExisting = GetOrCreateRole(adminName);
            var engineerRoleExisting = GetOrCreateRole(engineerName);
            await db.SaveChangesAsync();

            // Переводим пользователей со старых ролей (Мастер, Оператор и т.п.) на «Инженер»,
            // затем удаляем лишние роли — иначе СУБД не позволит их удалить из-за внешних ключей.
            var usersToFix = await db.Users.Include(u => u.Role).ToListAsync();
            foreach (var user in usersToFix)
            {
                var roleName = user.Role?.Name ?? "";
                if (!roleName.Equals(adminName, StringComparison.OrdinalIgnoreCase) &&
                    !roleName.Equals(engineerName, StringComparison.OrdinalIgnoreCase))
                {
                    user.RoleId = engineerRoleExisting.Id;
                }
            }
            await db.SaveChangesAsync();

            foreach (var role in existingRoles
                         .Where(r => !r.Name.Equals(adminName, StringComparison.OrdinalIgnoreCase) &&
                                     !r.Name.Equals(engineerName, StringComparison.OrdinalIgnoreCase))
                         .ToList())
            {
                db.Roles.Remove(role);
            }
            await db.SaveChangesAsync();

            if (!await db.Users.AnyAsync())
            {
                db.Users.Add(new User
                {
                    FullName = "Администратор",
                    Username = "admin",
                    PasswordHash = EncryptPassword("admin123"),
                    Position = "Администратор",
                    Status = EmployeeStatus.Работает,
                    RoleId = adminRoleExisting.Id
                });
                await db.SaveChangesAsync();
            }
        }

        // Пароли хранятся как SHA-256 хеш в Base64 (необратимо).
        public static string HashPassword(string password)
        {
            using var sha256 = SHA256.Create();
            return Convert.ToBase64String(sha256.ComputeHash(Encoding.UTF8.GetBytes(password)));
        }

        // Проверка пароля при входе: сравнение SHA-256 хешей.
        // Дополнительно поддерживаются старые записи, сохранённые через AES:
        // если хеш не совпал, пробуем расшифровать значение и сравнить пароль.
        public static bool VerifyPassword(string stored, string password)
        {
            if (string.IsNullOrEmpty(stored) || password == null)
            {
                return false;
            }

            if (string.Equals(HashPassword(password), stored, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return TryDecryptPassword(stored) == password;
        }

        // Сохранение пароля: всегда SHA-256 хеш.
        public static string EncryptPassword(string password) => HashPassword(password);

        // SHA-256 необратим, поэтому «показать пароль» невозможно — возвращаем пусто.
        public static string TryDecryptPassword(string stored)
        {
            return DecryptAesPasswordOrEmpty(stored);
        }

        // Расшифровка старых AES-записей (для совместимости). Новых записей SHA-256
        // не касается: их длина/структура не совпадают с форматом AES.
        private static readonly byte[] AesKey =
            Encoding.UTF8.GetBytes("ProductionApp!2026_SecretKey1234"); // 32 байта — AES-256

        private static string DecryptAesPasswordOrEmpty(string stored)
        {
            try
            {
                if (string.IsNullOrEmpty(stored))
                {
                    return "";
                }

                byte[] data = Convert.FromBase64String(stored);
                using var aes = Aes.Create();
                aes.Key = AesKey;
                aes.Mode = CipherMode.CBC;
                int ivLength = aes.IV.Length;
                if (data.Length <= ivLength)
                {
                    return ""; // хеш SHA-256 — не расшифровывается
                }

                aes.IV = data[..ivLength];
                using var decryptor = aes.CreateDecryptor();
                byte[] plain = decryptor.TransformFinalBlock(data, ivLength, data.Length - ivLength);
                int pad = plain[^1];
                if (pad <= 0 || pad > plain.Length)
                {
                    return "";
                }

                return Encoding.UTF8.GetString(plain[..^pad]);
            }
            catch
            {
                return "";
            }
        }

        // === Твоя логика attach — без изменений ===
        private static async Task AttachExistingFilesAsync(SqlConnection master)
        {
            using var command = master.CreateCommand();
            command.CommandText = """
                SELECT DB_ID(N'ProductionDB'),
                       CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultDataPath')),
                       CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultLogPath'));
                """;
            string dataPath;
            string logPath;
            await using (var reader = await command.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync() || !reader.IsDBNull(0))
                {
                    return;
                }

                string dataFolder = reader.IsDBNull(1)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    : reader.GetString(1);
                string logFolder = reader.IsDBNull(2) ? dataFolder : reader.GetString(2);
                dataPath = Path.Combine(dataFolder, "ProductionDB.mdf");
                logPath = Path.Combine(logFolder, "ProductionDB_log.ldf");
            }

            bool hasData = File.Exists(dataPath);
            bool hasLog = File.Exists(logPath);
            if (!hasData && !hasLog)
            {
                return;
            }

            if (!hasData || !hasLog)
            {
                string missing = hasData ? logPath : dataPath;
                throw new FileNotFoundException("Для подключения существующей базы не найден файл " + missing);
            }

            string dataFile = dataPath.Replace("'", "''");
            string logFile = logPath.Replace("'", "''");
            command.CommandText = $"""
                CREATE DATABASE [ProductionDB] ON
                    (FILENAME = N'{dataFile}'),
                    (FILENAME = N'{logFile}')
                FOR ATTACH;
                """;
            await command.ExecuteNonQueryAsync();
        }
    }
}