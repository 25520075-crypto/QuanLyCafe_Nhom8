using System;
using System.Data;
using Protocol;
using QuanLyCafe_Nhom8.DAL;

namespace QuanLyCafe_Nhom8.Services
{
    public class UserProxyService
    {
        private readonly UserDAL _localDal = new UserDAL();
        public bool UseNetworkClient { get; set; } = false;

        public UserDTO Login(string username, string password)
        {
            return _localDal.CheckLogin(username, password);
        }

        public bool CheckEmailExists(string email)
        {
            return _localDal.CheckEmailExist(email);
        }

        public bool ResetPasswordByEmail(string email, string newPassword)
        {
            return _localDal.UpdatePasswordByEmail(email, newPassword);
        }

        public DataTable GetAllUsers() => _localDal.GetAllUsers();
    }
}
