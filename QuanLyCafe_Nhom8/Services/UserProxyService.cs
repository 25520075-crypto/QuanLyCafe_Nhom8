using System;
using System.Data;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Protocol;

namespace QuanLyCafe_Nhom8.Services
{
    public class UserProxyService
    {
        public bool UseNetworkClient { get; set; } = true;

        public async Task<UserDTO> LoginAsync(string username, string password)
        {
            return await NetworkClient.Instance.LoginAsync(username, password);
        }

        public async Task<bool> CheckEmailExistsAsync(string email)
        {
            var res = await NetworkClient.Instance.SendRequestAsync(MsgType.FORGOT_SEND_OTP_REQ, new { Email = email });
            return res != null && res.Success;
        }

        public async Task<bool> ResetPasswordByEmailAsync(string email, string otp, string newPassword)
        {
            var res = await NetworkClient.Instance.SendRequestAsync(MsgType.FORGOT_RESET_PASS_REQ, new
            {
                Email = email,
                Otp = otp,
                NewPassword = newPassword
            });
            return res != null && res.Success;
        }

        public async Task<DataTable> GetAllUsersAsync()
        {
            var res = await NetworkClient.Instance.SendRequestAsync(MsgType.GET_USERS_REQ, new { });
            if (res != null && res.Success && !string.IsNullOrEmpty(res.PayloadJson))
            {
                return JsonConvert.DeserializeObject<DataTable>(res.PayloadJson);
            }
            return new DataTable();
        }
    }
}
