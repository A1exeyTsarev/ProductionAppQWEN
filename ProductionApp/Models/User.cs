using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ProductionApp.Models
{
    public class User
    {
        public int Id { get; set; }
        public string FullName { get; set; } = "";
        public string Username { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public string Position { get; set; } = "";
        public EmployeeStatus Status { get; set; } = EmployeeStatus.Работает;

        public int RoleId { get; set; }
        public Role Role { get; set; } = null!;
    }
}
