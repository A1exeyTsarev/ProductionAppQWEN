using ProductionApp.Models;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace ProductionApp
{
    /// <summary>
    /// Строка таблицы «Регистрация нового пользователя».
    /// </summary>
    public class UserRow : INotifyPropertyChanged
    {
        private static readonly string[] AllStatusNames =
            { "Работает", "Уволился", "В отпуске" };

        public int Id { get; set; }
        public string FullName { get; set; } = "";
        public string Username { get; set; } = "";
        public string Position { get; set; } = "";
        public string Password { get; set; } = ""; // пусто — храним только хеш

        public List<string> Statuses => AllStatusNames.ToList();

        public List<Role> AllRoles { get; set; } = new List<Role>();

        private string _status = "Работает";
        public string Status
        {
            get => _status;
            set { _status = value; OnPropertyChanged(); }
        }

        private Role _role = new Role();
        public Role Role
        {
            get => _role;
            set { _role = value; OnPropertyChanged(); }
        }

        public static string StatusToText(EmployeeStatus status) => status switch
        {
            EmployeeStatus.Уволился => "Уволился",
            EmployeeStatus.ВОтпуске => "В отпуске",
            _ => "Работает"
        };

        public static EmployeeStatus TextToStatus(string text) => text switch
        {
            "Уволился" => EmployeeStatus.Уволился,
            "В отпуске" => EmployeeStatus.ВОтпуске,
            _ => EmployeeStatus.Работает
        };

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
