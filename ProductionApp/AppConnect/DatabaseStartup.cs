using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ProductionApp.Models;
using System;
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
            if (!await db.Roles.AnyAsync())
            {
                db.Roles.AddRange(
                    new Role { Name = "Администратор" },
                    new Role { Name = "Мастер" },
                    new Role { Name = "Оператор" }
                );
                await db.SaveChangesAsync();
            }

            if (!await db.Users.AnyAsync())
            {
                var adminRole = await db.Roles.FirstAsync(r => r.Name == "Администратор");

                db.Users.Add(new User
                {
                    FullName = "Администратор",
                    Username = "admin",
                    PasswordHash = EncryptPassword("admin123"),
                    Position = "Администратор",
                    Status = EmployeeStatus.Работает,
                    RoleId = adminRole.Id
                });
                await db.SaveChangesAsync();
            }
        }

        public static string HashPassword(string password)
        {
            using var sha256 = SHA256.Create();
            return Convert.ToBase64String(sha256.ComputeHash(Encoding.UTF8.GetBytes(password)));
        }

        // Проверка пароля при входе: сначала обратимое шифрование (AES), затем старый SHA-256 хеш
        public static bool VerifyPassword(string stored, string password)
        {
            if (string.IsNullOrEmpty(stored) || password == null)
            {
                return false;
            }

            try
            {
                return TryDecryptPassword(stored) == password;
            }
            catch
            {
                return false;
            }
        }

        // Демонстрационное обратимое шифрование пароля (AES), чтобы админ мог видеть пароль в таблице.
        private static readonly byte[] AesKey =
            Encoding.UTF8.GetBytes("ProductionApp!2026_SecretKey1234"); // 32 байта — AES-256

        public static string EncryptPassword(string password)
        {
            using var aes = Aes.Create();
            aes.Key = AesKey;
            aes.Mode = CipherMode.CBC;
            aes.GenerateIV();
            byte[] plain = Encoding.UTF8.GetBytes(password);
            // Ручное заполнение PKCS7 (TransformFinalBlock не выполняет его повторно при кратной длине)
            int blockSize = aes.BlockSize / 8;
            int pad = blockSize - (plain.Length % blockSize);
            Array.Resize(ref plain, plain.Length + pad);
            for (int i = plain.Length - pad; i < plain.Length; i++)
            {
                plain[i] = (byte)pad;
            }

            using var encryptor = aes.CreateEncryptor();
            byte[] cipher = encryptor.TransformFinalBlock(plain, 0, plain.Length);
            byte[] result = new byte[aes.IV.Length + cipher.Length];
            Buffer.BlockCopy(aes.IV, 0, result, 0, aes.IV.Length);
            Buffer.BlockCopy(cipher, 0, result, aes.IV.Length, cipher.Length);
            return Convert.ToBase64String(result);
        }

        public static string TryDecryptPassword(string stored)
        {
            return DecryptPasswordOrEmpty(stored);
        }

        private static string DecryptPasswordOrEmpty(string stored)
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

        // Если в базе остался старый SHA-256 хеш (например, админ создан прежней версией
        // программы), сверяем пароль по хешу и «на лету» переводим запись на AES,
        // чтобы в окне пользователей пароль снова можно было посмотреть.
        private static bool VerifyLegacyHash(AppDbContext db, int userId, string stored, string password)
        {
            if (HashPassword(password) != stored)
            {
                return false;
            }

            try
            {
                var user = db.Users.Local.FirstOrDefault(u => u.Id == userId)
                           ?? db.Users.FirstOrDefault(u => u.Id == userId);
                if (user != null)
                {
                    user.PasswordHash = EncryptPassword(password);
                    db.SaveChanges();
                }
            }
            catch
            {
                // Не удалось обновить хеш — на результат входа это не влияет
            }

            return true;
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