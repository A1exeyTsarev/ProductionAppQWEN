using ProductionApp.Models;

namespace ProductionApp
{
    /// <summary>
    /// Хранит текущего вошедшего пользователя после авторизации.
    /// </summary>
    public static class UserSession
    {
        public static User? Current { get; set; }

        public static bool IsAdmin =>
            Current != null && Current.Role != null &&
            Current.Role.Name.Equals("Администратор", System.StringComparison.OrdinalIgnoreCase);
    }
}
