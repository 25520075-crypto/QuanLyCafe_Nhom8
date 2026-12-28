using System;
using System.Collections.Concurrent;
using System.Configuration;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Protocol;
using CafeServer.DAL;
using CafeServer.Services;

namespace CafeServer
{
    internal class ClientSession
    {
        public string SessionId { get; } = Guid.NewGuid().ToString("N");
        public TcpClient Client { get; set; }
        public Stream Stream { get; set; }
        public SemaphoreSlim SendLock { get; } = new SemaphoreSlim(1, 1);
        public string Username { get; set; } = "";
        public string Role { get; set; } = ""; // "Admin" hoặc "Staff"
        public bool IsAdmin => Role.Equals("Admin", StringComparison.OrdinalIgnoreCase);
    }

    internal class Program
    {
        private static readonly ConcurrentDictionary<string, ClientSession> _sessions = new ConcurrentDictionary<string, ClientSession>();
        private static readonly ConcurrentDictionary<int, object> _tableLocks = new ConcurrentDictionary<int, object>();
        // Các lần gửi lại cùng mã luôn chờ cùng khóa, không giữ lại GUID sau khi đồng bộ.
        private static readonly object[] _offlineTxLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
        private static readonly ConcurrentDictionary<string, (string Otp, DateTime Expiry)> _otpStore = new ConcurrentDictionary<string, (string, DateTime)>();

        private static bool _tlsEnabled = false;
        private static X509Certificate2 _serverCertificate = null;

        private static UserDAL _userDal;
        private static MenuDAL _menuDal;
        private static PosServiceDAL _posDal;
        private static ServerDataAdapter _adapter;

        static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.Title = "COFFEE FEFA SERVER - NHÓM 8";
            Console.WriteLine("=================================================");
            Console.WriteLine("   COFFEE FEFA TCP/UDP SERVER - NHÓM 8 (UIT)     ");
            Console.WriteLine("=================================================");

            // Kiểm tra kết nối SQL Server ngay khi khởi động (sau khi đã hiển thị banner)
            Console.WriteLine("[SQL] Đang kiểm tra kết nối SQL Server...");
            if (DatabaseHelper.EnsureWorkingConnection(out string sqlSource, out string sqlErr))
            {
                Console.WriteLine($"[SQL] Đã chọn SQL Server instance: {sqlSource}");
                try
                {
                    _userDal = new UserDAL();
                    _menuDal = new MenuDAL();
                    _posDal = new PosServiceDAL();
                    _adapter = new ServerDataAdapter(_userDal, _menuDal, _posDal);

                    var tables = _posDal.GetAllTables();
                    Console.WriteLine($"[SQL] Kết nối CSDL CAFE thành công ({tables.Count} bàn/kênh).");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SQL ERROR] Không kết nối được SQL Server: {ex.Message}");
                }
            }
            else
            {
                Console.WriteLine($"[SQL ERROR] Không kết nối được SQL Server: {sqlErr}");
                Console.WriteLine("[SQL HINT] Vui lòng kiểm tra dịch vụ SQL Server (MSSQLSERVER) hoặc khóa 'CafeDbConnection' trong CafeServer.exe.config.");
                _userDal = new UserDAL();
                _menuDal = new MenuDAL();
                _posDal = new PosServiceDAL();
                _adapter = new ServerDataAdapter(_userDal, _menuDal, _posDal);
            }

            // Ưu tiên chứng chỉ triển khai, mặc định dùng chứng chỉ riêng của máy chủ.
            if (!InitializeTlsFromEnvironment())
            {
                Console.WriteLine("[TLS ERROR] Khởi động bị dừng để tránh hạ cấp xuống kết nối không mã hóa.");
                Environment.ExitCode = 1;
                return;
            }

            // Chạy UDP Discovery Responder nền
            Task.Run(() => RunUdpDiscoveryAsync());

            // Chạy TCP Server đa luồng
            TcpListener listener = new TcpListener(IPAddress.Any, FramingHelper.DefaultTcpPort);
            try
            {
                listener.Start();
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"[TCP ERROR] Không thể mở cổng {FramingHelper.DefaultTcpPort}: {ex.Message}");
                Console.WriteLine("[TCP HINT] Có thể một tiến trình CafeServer khác hoặc ứng dụng khác đang chiếm cổng này.");
                if (!Console.IsInputRedirected && Environment.UserInteractive)
                {
                    Console.WriteLine("Nhấn phím bất kỳ để thoát...");
                    Console.ReadKey(true);
                }
                Environment.ExitCode = 1;
                return;
            }

            Console.WriteLine($"[TCP] Đang lắng nghe tại cổng {FramingHelper.DefaultTcpPort} (TLS: {(_tlsEnabled ? "BẬT - TLS 1.2" : "TẮT - Plaintext")})...");
            Console.WriteLine($"[UDP] Discovery đang lắng nghe tại cổng {FramingHelper.DefaultUdpPort}...\n");

            while (true)
            {
                TcpClient client = listener.AcceptTcpClient();
                Task.Run(() => HandleClientConnectionAsync(client));
            }
        }

        private static async Task RunUdpDiscoveryAsync()
        {
            UdpClient udp = null;
            try
            {
                udp = new UdpClient(FramingHelper.DefaultUdpPort);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[UDP WARN] Không thể mở cổng Discovery {FramingHelper.DefaultUdpPort}: {ex.Message}");
                return;
            }

            using (udp)
            {
                while (true)
                {
                    try
                    {
                        UdpReceiveResult res = await udp.ReceiveAsync();
                        string msg = Encoding.UTF8.GetString(res.Buffer).Trim();
                        if (msg == FramingHelper.DiscoveryRequest)
                        {
                            byte[] reply = Encoding.UTF8.GetBytes($"{FramingHelper.DiscoveryResponsePrefix}{FramingHelper.DefaultTcpPort}");
                            await udp.SendAsync(reply, reply.Length, res.RemoteEndPoint);
                            Console.WriteLine($"[UDP] Phản hồi dò tìm Server tới {res.RemoteEndPoint}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[UDP WARN] {ex.Message}");
                    }
                }
            }
        }

        private static bool InitializeTlsFromEnvironment()
        {
            string tlsFlag = (Environment.GetEnvironmentVariable("CAFE_TLS_ENABLED")
                              ?? ConfigurationManager.AppSettings["TlsEnabled"]
                              ?? "").Trim();
            string certPath = (Environment.GetEnvironmentVariable("CAFE_TLS_CERT_PATH")
                               ?? ConfigurationManager.AppSettings["TlsCertPath"]
                               ?? "").Trim();
            string certPassword = Environment.GetEnvironmentVariable("CAFE_TLS_CERT_PASSWORD") ?? "";

            bool explicitlyDisabled = tlsFlag.Equals("false", StringComparison.OrdinalIgnoreCase) || tlsFlag == "0";
            bool explicitlyEnabled = tlsFlag.Equals("true", StringComparison.OrdinalIgnoreCase) || tlsFlag == "1";

            if (explicitlyDisabled)
            {
                _tlsEnabled = false;
                Console.WriteLine("[TLS WARN] Đang TẮT TLS theo biến môi trường CAFE_TLS_ENABLED=false (chỉ dùng debug/Wireshark).");
                return true;
            }

            if (!explicitlyEnabled && tlsFlag.Length != 0)
            {
                Console.WriteLine("[TLS ERROR] CAFE_TLS_ENABLED phải là true/false hoặc 1/0.");
                return false;
            }

            if ((explicitlyEnabled || certPath.Length != 0) && !File.Exists(certPath))
            {
                Console.WriteLine($"[TLS ERROR] Không tìm thấy file chứng chỉ .pfx tại CAFE_TLS_CERT_PATH='{certPath}'.");
                return false;
            }

            try
            {
                string pinFile = LocalServerCertificate.ThumbprintPath;
                _serverCertificate = certPath.Length == 0
                    ? LocalCertificateStore.LoadOrCreate(Path.GetDirectoryName(pinFile))
                    : new X509Certificate2(certPath, certPassword);
                if (!_serverCertificate.HasPrivateKey || DateTime.Now < _serverCertificate.NotBefore ||
                    DateTime.Now > _serverCertificate.NotAfter)
                {
                    Console.WriteLine("[TLS ERROR] Chứng chỉ không chứa khóa riêng hoặc nằm ngoài thời hạn sử dụng.");
                    return false;
                }
                if (certPath.Length == 0) File.WriteAllText(pinFile, _serverCertificate.Thumbprint);
                _tlsEnabled = true;
                Console.WriteLine($"[TLS] Nạp chứng chỉ thành công: {_serverCertificate.Subject} (Thumbprint: {_serverCertificate.Thumbprint})");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TLS ERROR] Không thể nạp chứng chỉ .pfx: {ex.Message}");
                return false;
            }
        }

        private static async Task HandleClientConnectionAsync(TcpClient tcpClient)
        {
            string remoteIp = tcpClient.Client.RemoteEndPoint?.ToString() ?? "Unknown";
            Stream activeStream = null;
            ClientSession session = null;

            try
            {
                try
                {
                    tcpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                }
                catch { }

                NetworkStream rawStream = tcpClient.GetStream();
                if (_tlsEnabled)
                {
                    SslStream sslStream = new SslStream(rawStream, leaveInnerStreamOpen: false);
                    activeStream = sslStream;

                    Task authTask = sslStream.AuthenticateAsServerAsync(
                        _serverCertificate,
                        clientCertificateRequired: false,
                        enabledSslProtocols: SslProtocols.Tls12,
                        checkCertificateRevocation: false);
                    Task completed = await Task.WhenAny(authTask, Task.Delay(5000)).ConfigureAwait(false);
                    if (completed != authTask)
                    {
                        Console.WriteLine($"[TLS] Hết thời gian bắt tay TLS với {remoteIp}.");
                        return;
                    }
                    await authTask.ConfigureAwait(false);
                    Console.WriteLine($"[TLS] Bắt tay thành công với {remoteIp} ({sslStream.SslProtocol}, {sslStream.CipherAlgorithm})");
                }
                else
                {
                    activeStream = rawStream;
                }

                session = new ClientSession
                {
                    Client = tcpClient,
                    Stream = activeStream
                };
                _sessions[session.SessionId] = session;
                Console.WriteLine($"[+] Kết nối mới: {remoteIp} (Session: {session.SessionId.Substring(0, 6)})");

                while (tcpClient.Connected)
                {
                    PacketMessage req = await FramingHelper.ReceivePacketAsync(session.Stream).ConfigureAwait(false);
                    if (req == null) break;

                    PacketMessage res = await ProcessRequestAsync(session, req).ConfigureAwait(false);
                    if (res != null)
                    {
                        res.RequestId = req.RequestId;
                        await SendToSessionAsync(session, res).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[!] Ngắt bất thường ({remoteIp}): {ex.Message}");
            }
            finally
            {
                if (session != null)
                {
                    _sessions.TryRemove(session.SessionId, out _);
                }
                try { activeStream?.Dispose(); } catch { }
                try { tcpClient.Close(); } catch { }
                Console.WriteLine($"[-] Đã ngắt kết nối: {remoteIp}");
            }
        }

        private static async Task<PacketMessage> ProcessRequestAsync(ClientSession session, PacketMessage req)
        {
            try
            {
                JObject data = string.IsNullOrWhiteSpace(req.PayloadJson) ? new JObject() : JObject.Parse(req.PayloadJson);

                bool isPublicRequest = req.Type == MsgType.PING
                                    || req.Type == MsgType.LOGIN_REQ
                                    || req.Type == MsgType.FORGOT_SEND_OTP_REQ
                                    || req.Type == MsgType.FORGOT_RESET_PASS_REQ;
                if (!isPublicRequest && string.IsNullOrWhiteSpace(session.Username))
                {
                    return Fail(MsgType.AUTH_REQUIRED, "AUTH_REQUIRED", "Phiên làm việc chưa đăng nhập! Vui lòng đăng nhập lại.");
                }

                switch (req.Type)
                {
                    case MsgType.CHAT_MESSAGE:
                        await BroadcastAsync(new PacketMessage { Type = MsgType.CHAT_MESSAGE, PayloadJson = req.PayloadJson });
                        return Ok(req.Type, new { Sent = true });

                    case MsgType.PING:
                        return new PacketMessage { Type = MsgType.PONG };

                    // ================= AUTH & USER =================
                    case MsgType.LOGIN_REQ:
                        {
                            string u = data["Username"]?.ToString() ?? "";
                            string p = data["Password"]?.ToString() ?? "";
                            UserDTO user = _userDal.CheckLogin(u, p);
                            if (user == null)
                                return Fail(MsgType.AUTH_FAIL, "AUTH_FAIL", "Sai tên đăng nhập, mật khẩu hoặc tài khoản bị khóa!");

                            session.Username = user.Username;
                            session.Role = user.Role;
                            Console.WriteLine($"[AUTH] {user.Username} ({user.Role}) đăng nhập thành công.");
                            return Ok(MsgType.LOGIN_OK, user);
                        }

                    case MsgType.FORGOT_SEND_OTP_REQ:
                        {
                            string email = data["Email"]?.ToString()?.Trim() ?? "";
                            if (!_userDal.CheckEmailExist(email))
                                return Fail(req.Type, "EMAIL_NOT_FOUND", "Gmail này chưa được liên kết với tài khoản nào!");

                            string otp = AuthService.GenerateOTP();
                            if (!AuthService.SendOtpEmail(email, otp, "Khôi phục mật khẩu", out string err))
                                return Fail(req.Type, "SMTP_ERROR", err);

                            _otpStore[$"FORGOT:{email.ToLower()}"] = (otp, DateTime.Now.AddMinutes(5));
                            return Ok(req.Type, new { Sent = true }, "Đã gửi mã OTP qua Gmail!");
                        }

                    case MsgType.FORGOT_RESET_PASS_REQ:
                        {
                            string email = data["Email"]?.ToString()?.Trim() ?? "";
                            string inputOtp = data["Otp"]?.ToString()?.Trim() ?? "";
                            string newPass = data["NewPassword"]?.ToString()?.Trim() ?? "";

                            if (!VerifyStoredOtp($"FORGOT:{email.ToLower()}", inputOtp, out string otpErr))
                                return Fail(req.Type, "INVALID_OTP", otpErr);

                            bool updated = _userDal.UpdatePasswordByEmail(email, newPass);
                            return updated ? Ok(req.Type, new { Updated = true }) : Fail(req.Type, "DB_ERROR", "Không thể cập nhật mật khẩu.");
                        }

                    case MsgType.GET_USERS_REQ:
                        if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin được xem danh sách nhân sự!");
                        return Ok(req.Type, _adapter.GetAllUsersDto());

                    case MsgType.ADMIN_SEND_CREATE_OTP_REQ:
                        {
                            if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền này!");
                            string u = data["Username"]?.ToString()?.Trim() ?? "";
                            string email = data["Email"]?.ToString()?.Trim() ?? "";
                            if (_userDal.IsUsernameOrEmailExist(u, email))
                                return Fail(req.Type, "DUPLICATE_USER", "Tên đăng nhập hoặc Gmail đã tồn tại!");

                            string otp = AuthService.GenerateOTP();
                            if (!AuthService.SendOtpEmail(email, otp, $"Xác thực liên kết tài khoản mới [{u}]", out string err))
                                return Fail(req.Type, "SMTP_ERROR", err);

                            _otpStore[$"CREATE:{email.ToLower()}"] = (otp, DateTime.Now.AddMinutes(5));
                            return Ok(req.Type, new { Sent = true });
                        }

                    case MsgType.ADMIN_CREATE_USER_REQ:
                        {
                            if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền tạo tài khoản!");
                            string email = data["Email"]?.ToString()?.Trim() ?? "";
                            string otp = data["Otp"]?.ToString()?.Trim() ?? "";
                            if (!VerifyStoredOtp($"CREATE:{email.ToLower()}", otp, out string otpErr))
                                return Fail(req.Type, "INVALID_OTP", otpErr);

                            bool created = _userDal.CreateAccountByAdmin(
                                data["Username"]?.ToString(),
                                data["Password"]?.ToString(),
                                data["FullName"]?.ToString(),
                                data["Role"]?.ToString(),
                                email);
                            return created ? Ok(req.Type, new { Created = true }) : Fail(req.Type, "DB_ERROR", "Tạo tài khoản thất bại.");
                        }

                    case MsgType.DELETE_USER_REQ:
                        {
                            if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền xóa nhân viên!");
                            int userId = data["UserId"]?.Value<int>() ?? 0;
                            if (userId <= 0)
                                return Fail(req.Type, "INVALID_USER_ID", "Mã định danh UserId không hợp lệ!");
                            return Ok(req.Type, new { Deleted = _userDal.DeleteUser(userId) });
                        }

                    case MsgType.TOGGLE_USER_REQ:
                        {
                            if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền khóa/mở tài khoản!");
                            int userId = data["UserId"]?.Value<int>() ?? 0;
                            if (userId <= 0)
                                return Fail(req.Type, "INVALID_USER_ID", "Mã định danh UserId không hợp lệ!");
                            return Ok(req.Type, new { Toggled = _userDal.ToggleUserActiveStatus(userId, data["CurrentStatus"]?.Value<bool>() ?? false) });
                        }

                    case MsgType.VERIFY_MANAGER_REQ:
                        {
                            bool approved = _posDal.VerifyManagerAccount(data["Username"]?.ToString(), data["Password"]?.ToString(), out string managerName);
                            return Ok(req.Type, new ManagerVerifyResponseDTO { IsApproved = approved, ManagerFullName = managerName });
                        }

                    // ================= MENU & CATEGORY =================
                    case MsgType.GET_CATEGORIES_REQ:
                        return Ok(req.Type, _adapter.GetAllCategoriesDto());

                    case MsgType.ADD_CATEGORY_REQ:
                        if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền thêm danh mục!");
                                                bool catAdded = _menuDal.AddCategory(data["CategoryName"]?.ToString());
                        if (catAdded) await BroadcastAsync(new PacketMessage { Type = MsgType.MENU_UPDATED });
                        return Ok(req.Type, new { Added = catAdded });

                    case MsgType.GET_ACTIVE_PRODUCTS_REQ:
                        return Ok(req.Type, _posDal.GetActiveProducts());

                    case MsgType.GET_ALL_PRODUCTS_REQ:
                        return Ok(req.Type, _adapter.GetProductsForManagerDto(
                            data["CategoryId"]?.Value<int>() ?? 0,
                            data["Keyword"]?.ToString() ?? ""));

                    case MsgType.INSERT_PRODUCT_REQ:
                        if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền thêm món!");
                        bool inserted = _menuDal.InsertProduct(
                            data["CategoryId"].Value<int>(),
                            data["ProductName"].ToString(),
                            data["Price"].Value<decimal>(),
                            data["ImagePath"]?.ToString() ?? "",
                            data["IsActive"].Value<bool>());
                        if (inserted) await BroadcastAsync(new PacketMessage { Type = MsgType.MENU_UPDATED });
                        return Ok(req.Type, new { Inserted = inserted });

                    case MsgType.UPDATE_PRODUCT_REQ:
                        if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền sửa món!");
                        bool updatedProd = _menuDal.UpdateProduct(
                            data["ProductId"].Value<int>(),
                            data["CategoryId"].Value<int>(),
                            data["ProductName"].ToString(),
                            data["Price"].Value<decimal>(),
                            data["ImagePath"]?.ToString() ?? "",
                            data["IsActive"].Value<bool>());
                        if (updatedProd) await BroadcastAsync(new PacketMessage { Type = MsgType.MENU_UPDATED });
                        return Ok(req.Type, new { Updated = updatedProd });

                    case MsgType.TOGGLE_PRODUCT_REQ:
                        if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền đổi trạng thái món!");
                        bool toggledProd = _menuDal.ToggleProductStatus(data["ProductId"].Value<int>(), data["CurrentStatus"].Value<bool>());
                        if (toggledProd) await BroadcastAsync(new PacketMessage { Type = MsgType.MENU_UPDATED });
                        return Ok(req.Type, new { Toggled = toggledProd });

                    case MsgType.DELETE_PRODUCT_REQ:
                        {
                            if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin có quyền xóa món!");
                            int prodId = data["ProductId"].Value<int>();
                            if (_menuDal.IsProductUsedInBills(prodId))
                                return Fail(req.Type, "PRODUCT_IN_USE", "Món đã từng xuất hiện trong hóa đơn cũ, chỉ có thể chuyển sang Ngừng bán!");

                            bool deletedProd = _menuDal.DeleteProduct(prodId);
                            if (deletedProd) await BroadcastAsync(new PacketMessage { Type = MsgType.MENU_UPDATED });
                            return Ok(req.Type, new { Deleted = deletedProd });
                        }

                    // ================= POS, BÀN, ORDER & THANH TOÁN =================
                    case MsgType.GET_TABLES_REQ:
                        return Ok(req.Type, _posDal.GetAllTables());

                    case MsgType.GET_BILL_DETAILS_REQ:
                        return Ok(req.Type, _adapter.GetBillDetailsByTableDto(data["TableId"].Value<int>()));

                    case MsgType.ADD_ITEM_REQ:
                        {
                            int tableId = data["TableId"]?.Value<int>() ?? 0;
                            int productId = data["ProductId"]?.Value<int>() ?? 0;
                            int quantity = data["Quantity"]?.Value<int>() ?? 0;
                            string note = (data["Note"]?.ToString() ?? "").Trim();
                            if (tableId <= 0 || productId <= 0 || quantity <= 0 || note.Length > 255)
                                return Fail(req.Type, "INVALID_PAYLOAD", "Kiểm tra bàn, món, số lượng và ghi chú (tối đa 255 ký tự).");
                            if (!ExecuteWithTableLock(tableId, () => _posDal.AddItemToTable(tableId, productId, quantity, note)))
                                return Fail(MsgType.TABLE_BUSY, "TABLE_BUSY", "Bàn đang được máy khác thao tác, vui lòng thử lại!");

                            await BroadcastAsync(new PacketMessage { Type = MsgType.TABLE_STATUS_CHANGED, PayloadJson = JsonConvert.SerializeObject(new { TableId = tableId }) });
                            return Ok(req.Type, new { Added = true });
                        }

                    case MsgType.REMOVE_QUANTITY_REQ:
                    case MsgType.REMOVE_ITEM_REQ:
                        {
                            bool legacy = req.Type == MsgType.REMOVE_ITEM_REQ;
                            if (data["TableId"]?.Type != JTokenType.Integer || data["BillDetailId"]?.Type != JTokenType.Integer ||
                                (legacy && data["Quantity"] != null) ||
                                (!legacy && (data["Quantity"]?.Type != JTokenType.Integer ||
                                             data["ExpectedQuantity"]?.Type != JTokenType.Integer)))
                                return Fail(req.Type, "INVALID_PAYLOAD", "Thông tin hủy món không hợp lệ.");

                            var removal = data.ToObject<RemoveQuantityRequestDTO>();
                            if (!legacy && (removal.Quantity < 1 || removal.Quantity > removal.ExpectedQuantity ||
                                string.IsNullOrWhiteSpace(removal.KitchenStatus)))
                                return Fail(req.Type, "INVALID_PAYLOAD", "Số lượng hủy không hợp lệ.");
                            int tableId = removal.TableId;
                            bool removed = false;
                            if (!ExecuteWithTableLock(tableId, () => removed = _posDal.RemoveBillDetailItem(removal, legacy)))
                                return Fail(MsgType.TABLE_BUSY, "TABLE_BUSY", "Bàn đang được máy khác thao tác!");

                            if (!removed)
                                return Fail(req.Type, "BILL_CHANGED", "Món đã thay đổi hoặc hóa đơn đã đóng. Vui lòng kiểm tra lại.");
                            await BroadcastAsync(new PacketMessage { Type = MsgType.TABLE_STATUS_CHANGED, PayloadJson = JsonConvert.SerializeObject(new { TableId = tableId }) });
                            return Ok(req.Type, new { Removed = true });
                        }

                    case MsgType.SEND_KITCHEN_REQ:
                        {
                            int tableId = data["TableId"].Value<int>();
                            int sentCount = _posDal.SendTableOrderToKitchen(tableId);
                            if (sentCount > 0)
                            {
                                await BroadcastAsync(new PacketMessage { Type = MsgType.KDS_NEW_ORDER, PayloadJson = JsonConvert.SerializeObject(new { TableId = tableId, SentCount = sentCount }) });
                            }
                            return Ok(req.Type, new { SentCount = sentCount });
                        }

                    case MsgType.MOVE_TABLE_REQ:
                        {
                            int srcId = data["SourceTableId"].Value<int>();
                            int dstId = data["TargetTableId"].Value<int>();
                            if (srcId == dstId)
                                return Fail(req.Type, "INVALID_TABLE", "Bàn nguồn và bàn đích không được trùng nhau!");
                            bool moved = false;
                            if (!ExecuteWithDualTableLock(srcId, dstId, () => moved = _posDal.MoveToEmptyTable(srcId, dstId)))
                                return Fail(MsgType.TABLE_BUSY, "TABLE_BUSY", "Một trong hai bàn đang được máy khác thao tác!");
                            if (!moved)
                                return Fail(req.Type, "TABLE_CHANGED", "Không thể chuyển bàn. Bàn nguồn phải có một hóa đơn mở và bàn đích phải trống. Hãy tải lại sơ đồ bàn.");

                            await BroadcastAsync(new PacketMessage { Type = MsgType.TABLE_STATUS_CHANGED, PayloadJson = JsonConvert.SerializeObject(new { TableId = dstId }) });
                            return Ok(req.Type, new { Moved = true });
                        }

                    case MsgType.MERGE_TABLE_REQ:
                        {
                            int srcId = data["SourceTableId"].Value<int>();
                            int dstId = data["TargetTableId"].Value<int>();
                            if (srcId == dstId)
                                return Fail(req.Type, "INVALID_TABLE", "Bàn nguồn và bàn đích không được trùng nhau!");
                            bool merged = false;
                            if (!ExecuteWithDualTableLock(srcId, dstId, () => merged = _posDal.MergeOccupiedTables(srcId, dstId)))
                                return Fail(MsgType.TABLE_BUSY, "TABLE_BUSY", "Một trong hai bàn đang được máy khác thao tác!");
                            if (!merged)
                                return Fail(req.Type, "TABLE_CHANGED", "Không thể gộp bàn. Mỗi bàn phải có đúng một hóa đơn mở. Hãy tải lại sơ đồ bàn.");

                            await BroadcastAsync(new PacketMessage { Type = MsgType.TABLE_STATUS_CHANGED, PayloadJson = JsonConvert.SerializeObject(new { TableId = dstId }) });
                            return Ok(req.Type, new { Merged = true });
                        }

                    case MsgType.GET_VIETQR_REQ:
                        {
                            decimal amount = data["Amount"].Value<decimal>();
                            string tableName = data["TableName"]?.ToString() ?? "";
                            using (Bitmap bmp = SmartPaymentService.GetQrBitmap(amount, tableName))
                            using (MemoryStream ms = new MemoryStream())
                            {
                                bmp.Save(ms, ImageFormat.Png);
                                string b64 = Convert.ToBase64String(ms.ToArray());
                                return Ok(req.Type, new QrResponseDTO { Base64Png = b64 });
                            }
                        }

                    case MsgType.CHECKOUT_REQ:
                        {
                            var checkout = data.ToObject<CheckoutRequestDTO>();
                            if (checkout.TableId <= 0 || checkout.BillId <= 0 ||
                                checkout.ExpectedItems == null || checkout.ExpectedItems.Count == 0)
                                return Fail(req.Type, "INVALID_CHECKOUT", "Thiếu thông tin hóa đơn. Vui lòng cập nhật POS và tải lại bàn.");

                            int tableId = checkout.TableId;
                            bool success = false;
                            decimal finalAmt = 0;
                            if (!ExecuteWithTableLock(tableId, () =>
                            {
                                success = _posDal.CheckoutTable(checkout, out finalAmt);
                            }))
                            {
                                return Fail(MsgType.TABLE_BUSY, "TABLE_BUSY", "Bàn đang được máy khác thanh toán!");
                            }

                            if (!success)
                                return Fail(req.Type, "BILL_CHANGED", "Hóa đơn đã thay đổi, đã đóng hoặc còn món chưa gửi pha chế. Hãy kiểm tra lại trước khi thu tiền.");

                            await BroadcastAsync(new PacketMessage { Type = MsgType.TABLE_STATUS_CHANGED, PayloadJson = JsonConvert.SerializeObject(new { TableId = tableId }) });
                            return Ok(req.Type, new CheckoutResponseDTO { IsSuccess = true, TableId = tableId, FinalAmount = finalAmt });
                        }

                    case MsgType.SYNC_OFFLINE_TX_REQ:
                        {
                            if (!Guid.TryParse(data["ClientTxId"]?.ToString(), out var txId) || txId == Guid.Empty)
                                return Fail(req.Type, "INVALID_OFFLINE_TX", "Dữ liệu hóa đơn ngoại tuyến hoặc ClientTxId không hợp lệ!");
                            var tx = data.ToObject<OfflineBillSyncDTO>();

                            OfflineSyncResponseDTO syncRes = null;
                            object txLock = _offlineTxLocks[(uint)txId.GetHashCode() % _offlineTxLocks.Length];
                            lock (txLock)
                            {
                                if (tx.TableId > 0)
                                {
                                    if (!ExecuteWithTableLock(tx.TableId, () =>
                                    {
                                        syncRes = _posDal.SyncOfflineTransaction(tx, session.Username);
                                    }))
                                    {
                                        return Fail(MsgType.TABLE_BUSY, "TABLE_BUSY", "Bàn đang được máy khác thao tác, sẽ thử đồng bộ lại!");
                                    }
                                }
                                else
                                {
                                    syncRes = _posDal.SyncOfflineTransaction(tx, session.Username);
                                }
                            }

                            string tableLabel = string.IsNullOrWhiteSpace(tx.TableName) ? $"Bàn #{tx.TableId}" : tx.TableName;
                            string methodLabel = string.IsNullOrWhiteSpace(tx.PaymentMethod) ? "Tiền mặt" : tx.PaymentMethod;

                            if (syncRes.IsDuplicate)
                            {
                                Console.WriteLine($"[OFFLINE-SYNC] Bỏ qua đơn trùng ClientTxId={tx.ClientTxId} (đã lưu tại Bill #{syncRes.ServerBillId}).");
                            }
                            else
                            {
                                Console.WriteLine($"[OFFLINE-SYNC] Đồng bộ thành công ClientTxId={tx.ClientTxId} -> Bill #{syncRes.ServerBillId} ({tableLabel}, {tx.FinalAmount:N0} VNĐ){(syncRes.HasConflict ? " [XUNG ĐỘT BÀN]" : "")}.");
                                await BroadcastAsync(new PacketMessage
                                {
                                    Type = MsgType.TABLE_STATUS_CHANGED,
                                    PayloadJson = JsonConvert.SerializeObject(new { TableId = tx.TableId })
                                });

                                string chatMsg = $"🔄 [ĐỒNG BỘ OFFLINE] {tableLabel}: +{tx.FinalAmount:N0} VNĐ ({methodLabel}) - Hóa đơn #{syncRes.ServerBillId}" +
                                                 (syncRes.HasConflict ? " ⚠️ (Xung đột bàn - đã ghi AuditLogs)" : "");
                                await BroadcastAsync(new PacketMessage
                                {
                                    Type = MsgType.CHAT_MESSAGE,
                                    PayloadJson = JsonConvert.SerializeObject(new { Text = chatMsg })
                                });
                            }

                            return Ok(req.Type, syncRes, syncRes.Message);
                        }

                    // ================= KDS & THỐNG KÊ =================
                    case MsgType.GET_PENDING_KDS_REQ:
                        return Ok(req.Type, _adapter.GetPendingKitchenItemsDto());

                    case MsgType.KDS_COMPLETE_ITEM_REQ:
                        {
                            int detailId = data["BillDetailId"].Value<int>();
                            _posDal.MarkKitchenItemDone(detailId);
                            await BroadcastAsync(new PacketMessage { Type = MsgType.KDS_ITEM_DONE, PayloadJson = JsonConvert.SerializeObject(new { BillDetailId = detailId }) });
                            return Ok(req.Type, new { Done = true });
                        }

                    case MsgType.STATS_REVENUE_REQ:
                        {
                            if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin được xem thống kê doanh thu!");
                            DateTime from = DateTime.Parse(data["FromDate"].ToString());
                            DateTime to = DateTime.Parse(data["ToDate"].ToString());
                            return Ok(req.Type, _adapter.GetRevenueStats(from, to));
                        }

                    case MsgType.GET_AUDIT_LOGS_REQ:
                        {
                            if (!session.IsAdmin)
                                return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ Admin được xem nhật ký hủy món!");

                            string sql = @"SELECT TOP 10
                                                a.LogId,
                                                a.ActionType,
                                                N'Hóa đơn #' + CAST(a.BillId AS NVARCHAR(20)) + N' - ' +
                                                ISNULL(p.ProductName, N'SP #' + CAST(a.ProductId AS NVARCHAR(20))) +
                                                N' (SL: ' + CAST(a.DeletedQuantity AS NVARCHAR(20)) + N')' AS Description,
                                                a.LogTime AS CreatedAt
                                           FROM AuditLogs a
                                           LEFT JOIN Products p ON a.ProductId = p.ProductId
                                           ORDER BY a.LogTime DESC";
                            return Ok(req.Type, DatabaseHelper.ExecuteQuery(sql, null));
                        }

                    case MsgType.SHIFT_CLOCK_REQ:
                        if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ quản lý được chốt ca.");
                        return Ok(req.Type, _adapter.GetDatabaseTime());

                    case MsgType.SHIFT_CLOSE_REQ:
                        {
                            if (!session.IsAdmin) return Fail(MsgType.PERMISSION_DENIED, "PERMISSION_DENIED", "Chỉ quản lý được chốt ca.");
                            if (data["ShiftStart"]?.Type != JTokenType.Date || data["ShiftEnd"]?.Type != JTokenType.Date)
                                return Fail(req.Type, "INVALID_SHIFT", "Hãy chọn giờ bắt đầu và kết thúc ca trên bản POS mới.");
                            DateTime start = data["ShiftStart"].Value<DateTime>();
                            DateTime end = data["ShiftEnd"].Value<DateTime>();
                            if (start.Year < 1753 || start >= end || end > _adapter.GetDatabaseTime())
                                return Fail(req.Type, "INVALID_SHIFT", "Khoảng giờ chốt ca không hợp lệ.");
                            var totals = _adapter.GetShiftTotals(start, end);
                            string msg = $"[CHỐT CA - {session.Username}] {start:dd/MM/yyyy HH:mm:ss} – {end:dd/MM/yyyy HH:mm:ss} | " +
                                         $"{totals.OrderCount} đơn | Thu: {totals.TotalRevenue:N0} VNĐ";
                            await BroadcastAsync(new PacketMessage
                            {
                                Type = MsgType.CHAT_MESSAGE,
                                PayloadJson = JsonConvert.SerializeObject(new { Text = msg })
                            });
                            return Ok(req.Type, new { Sent = true, totals.OrderCount, totals.TotalRevenue }, msg);
                        }

                    default:
                        return Fail(MsgType.ERROR, "UNKNOWN_MSG", $"Không hỗ trợ gói tin {req.Type}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERR] Xử lý {req.Type}: {ex.Message}");
                return Fail(MsgType.ERROR, "SERVER_EXCEPTION", ex.Message);
            }
        }

        // Khóa đồng thời theo TableId chống 2 máy đặt/thanh toán trùng bàn
        private static bool ExecuteWithTableLock(int tableId, Action action)
        {
            object lockObj = _tableLocks.GetOrAdd(tableId, _ => new object());
            if (!Monitor.TryEnter(lockObj, 500)) return false;
            try
            {
                action();
                return true;
            }
            finally
            {
                Monitor.Exit(lockObj);
            }
        }

        // Khóa 2 bàn theo thứ tự ID tăng dần để tránh Deadlock khi chuyển/gộp bàn
        private static bool ExecuteWithDualTableLock(int id1, int id2, Action action)
        {
            int first = Math.Min(id1, id2);
            int second = Math.Max(id1, id2);
            object lock1 = _tableLocks.GetOrAdd(first, _ => new object());
            object lock2 = _tableLocks.GetOrAdd(second, _ => new object());

            if (!Monitor.TryEnter(lock1, 500)) return false;
            try
            {
                if (!Monitor.TryEnter(lock2, 500)) return false;
                try
                {
                    action();
                    return true;
                }
                finally
                {
                    Monitor.Exit(lock2);
                }
            }
            finally
            {
                Monitor.Exit(lock1);
            }
        }

        private static bool VerifyStoredOtp(string key, string inputOtp, out string error)
        {
            error = "";
            if (!_otpStore.TryGetValue(key, out var entry))
            {
                error = "Chưa yêu cầu mã OTP hoặc mã đã được sử dụng!";
                return false;
            }
            if (DateTime.Now > entry.Expiry)
            {
                _otpStore.TryRemove(key, out _);
                error = "Mã OTP đã hết hạn (quá 5 phút)!";
                return false;
            }
            if (entry.Otp != inputOtp)
            {
                error = "Mã OTP không chính xác!";
                return false;
            }
            _otpStore.TryRemove(key, out _);
            return true;
        }

        private static PacketMessage Ok(MsgType type, object payload, string msg = "") =>
            new PacketMessage { Type = type, Success = true, PayloadJson = JsonConvert.SerializeObject(payload), Message = msg };

        private static PacketMessage Fail(MsgType type, string code, string msg) =>
            new PacketMessage { Type = type, Success = false, ErrorCode = code, Message = msg };

        private static async Task SendToSessionAsync(ClientSession session, PacketMessage packet)
        {
            await session.SendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (session.Stream != null && session.Client.Connected)
                    await FramingHelper.SendPacketAsync(session.Stream, packet).ConfigureAwait(false);
            }
            finally
            {
                session.SendLock.Release();
            }
        }

        private static async Task BroadcastAsync(PacketMessage packet)
        {
            foreach (var kv in _sessions)
            {
                try
                {
                    await SendToSessionAsync(kv.Value, packet);
                }
                catch
                {
                    // Bỏ qua client đã rớt mạng để không làm gián đoạn client khác
                }
            }
        }
    }
}


