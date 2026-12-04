using Microsoft.EntityFrameworkCore;
using ProductionApp.Models;
using System;
using System.Linq;
using System.Windows;

namespace ProductionApp
{
    public partial class AddUserWindow : Window
    {
        public User? CreatedUser { get; private set; }

        public AddUserWindow()
        {
            InitializeComponent();
            using var db = App.GetDbContext();
            var roles = db.Roles.AsNoTracking().OrderBy(r => r.Id).ToList();
            RoleBox.ItemsSource = roles;
            RoleBox.DisplayMemberPath = nameof(Role.Name);
            RoleBox.SelectedIndex = roles.Count > 0 ? 1 : 0; // по умолчанию не админ
            if (roles.Count == 1)
            {
                RoleBox.SelectedIndex = 0;
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            string fullName = FullNameBox.Text.Trim();
            string position = PositionBox.Text.Trim();
            string login = LoginBox.Text.Trim();
            string password = PasswordBox.Text.Trim();

            if (fullName.Length == 0 || login.Length == 0 || password.Length == 0)
            {
                StatusText.Text = "Заполните ФИО, логин и пароль.";
                return;
            }

            try
            {
                using var db = App.GetDbContext();
                if (db.Users.Any(u => u.Username == login))
                {
                    StatusText.Text = "Пользователь с таким логином уже существует.";
                    return;
                }

                if (RoleBox.SelectedItem is not Role role)
                {
                    StatusText.Text = "Выберите роль.";
                    return;
                }

                var user = new User
                {
                    FullName = fullName,
                    Position = position,
                    Username = login,
                    PasswordHash = DatabaseStartup.EncryptPassword(password),
                    Status = EmployeeStatus.Работает,
                    RoleId = role.Id
                };
                db.Users.Add(user);
                db.SaveChanges();

                user.Role = role;
                CreatedUser = user;
                DialogResult = true;
            }
            catch (Exception exception)
            {
                StatusText.Text = "Не удалось сохранить: " + exception.GetBaseException().Message;
            }
        }
    }
}
