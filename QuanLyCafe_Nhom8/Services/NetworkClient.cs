using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Protocol;

namespace QuanLyCafe_Nhom8.Services
{
    public sealed class ServerRequestException : Exception
    {
        public string ErrorCode { get; }

        internal ServerRequestException(PacketMessage response)
            : base(string.IsNullOrWhiteSpace(response.Message) ? response.ErrorCode : response.Message)
        {
            ErrorCode = response.ErrorCode;
        }
    }

    public sealed class NetworkClient
    {
        private static readonly Lazy<NetworkClient> _instance = new Lazy<NetworkClient>(() => new NetworkClient());
        public static NetworkClient Instance => _instance.Value;

        private volatile TcpClient _tcpClient;
        private volatile Stream _stream;
        // Khi kết nối lại, chỉ công bố luồng cho POS sau khi LOGIN_REQ thành công.
        private volatile Stream _readyStream;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _connectLock = new SemaphoreSlim(1, 1);
        private readonly object _authLock = new object();
        private string _sessionUsername;
        private string _sessionPassword;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<PacketMessage>> _pendingRequests =
            new ConcurrentDictionary<string, TaskCompletionSource<PacketMessage>>();

        private CancellationTokenSource _cts;
        private readonly object _lifecycleLock = new object();
        private bool _isStarted = false;
        private bool _exitHooked = false;
        private long _lastActivityTicksUtc = DateTime.UtcNow.Ticks;
        private readonly Stopwatch _heartbeatTimer = new Stopwatch();
        private string _pingRequestId;
        private long? _lastHeartbeatMs;

        // Đọc IP Azure VM từ App.config (để trống nếu muốn tự dò UDP trong LAN)
        public string ConfiguredServerIp { get; set; } =
            (ConfigurationManager.AppSettings["ServerIp"] ?? "").Trim();

        public bool UseTls { get; set; } = ParseBoolSetting("UseTls", true);
        public string ConfiguredTlsTargetHost { get; set; } =
            (ConfigurationManager.AppSettings["TlsTargetHost"] ?? "").Trim();
        public bool AllowSelfSignedCert { get; set; } = ParseBoolSetting("AllowSelfSignedCert", false);
        public string ConfiguredTlsThumbprint { get; set; } =
            NormalizeThumbprint(ConfigurationManager.AppSettings["TlsCertThumbprint"] ?? "");

        public string ServerHost { get; private set; } = "127.0.0.1";
        public int ServerPort { get; private set; } = FramingHelper.DefaultTcpPort;
        public bool IsConnected
        {
            get
            {
                var c = _tcpClient;
                var s = _readyStream;
                return s != null && ReferenceEquals(s, _stream) && c?.Client?.Connected == true;
            }
        }

        public string TransportLabel
        {
            get
            {
                lock (_lifecycleLock)
                {
                    if (!IsConnected) return "Ngoại tuyến";
                    if (!(_readyStream is SslStream tls)) return "TCP thường";
                    return tls.SslProtocol == SslProtocols.Tls12 ? "TLS 1.2" : tls.SslProtocol.ToString();
                }
            }
        }

        public long? LastHeartbeatMs
        {
            get { lock (_lifecycleLock) return IsConnected ? _lastHeartbeatMs : null; }
        }

        // Gọi khi đang giữ _lifecycleLock để không dùng lại độ trễ của phiên cũ.
        private void ResetHeartbeat()
        {
            _pingRequestId = null;
            _lastHeartbeatMs = null;
            _heartbeatTimer.Reset();
        }

        public event Action<MsgType, string> OnServerEventReceived;
        public event Action<bool, string> OnConnectionStateChanged;

        public readonly List<string> ChatHistory = new List<string>();
        private Form _activeChatForm = null;

        private NetworkClient() { }

        private static bool ParseBoolSetting(string key, bool defaultValue)
        {
            string raw = (ConfigurationManager.AppSettings[key] ?? "").Trim();
            if (raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1") return true;
            if (raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw == "0") return false;
            return defaultValue;
        }

        private static string NormalizeThumbprint(string raw) =>
            (raw ?? "").Replace(":", "").Replace(" ", "").Trim().ToUpperInvariant();

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_isStarted) return;
                _isStarted = true;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;

                if (!_exitHooked)
                {
                    _exitHooked = true;
                    Application.ApplicationExit += (s, e) => Stop();
                }

                Task.Run(() => MaintainConnectionLoopAsync(token));
                Task.Run(() => HeartbeatLoopAsync(token));
            }
        }

        // Đóng kết nối gọn gàng (gửi TCP FIN) khi thoát ứng dụng
        public void Stop()
        {
            CancellationTokenSource ctsToCancel;
            TcpClient clientToClose;
            Stream streamToClose;

            lock (_lifecycleLock)
            {
                if (!_isStarted) return;
                _isStarted = false;
                ctsToCancel = _cts;
                _cts = null;
                clientToClose = _tcpClient;
                streamToClose = _stream;
                _readyStream = null;
                ResetHeartbeat();
                _tcpClient = null;
                _stream = null;
                FailAllPendingRequests("Ứng dụng đang đóng kết nối.");
            }

            try { ctsToCancel?.Cancel(); } catch { }
            try { streamToClose?.Dispose(); } catch { }
            try { clientToClose?.Close(); } catch { }
            try { ctsToCancel?.Dispose(); } catch { }
        }

        // Tự dò Server qua UDP Broadcast cổng 9001 (chỉ dùng khi chạy LAN & không cấu hình IP Azure)
        private async Task<IPEndPoint> DiscoverLanServerAsync(int timeoutMs = 1200)
        {
            return await Task.Run(() =>
            {
                try
                {
                    using (UdpClient udp = new UdpClient())
                    {
                        udp.EnableBroadcast = true;
                        udp.Client.ReceiveTimeout = timeoutMs;

                        byte[] reqBytes = Encoding.UTF8.GetBytes(FramingHelper.DiscoveryRequest);
                        udp.Send(reqBytes, reqBytes.Length, new IPEndPoint(IPAddress.Broadcast, FramingHelper.DefaultUdpPort));

                        IPEndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);
                        byte[] respBytes = udp.Receive(ref remoteEp);
                        string resp = Encoding.UTF8.GetString(respBytes).Trim();

                        if (resp.StartsWith(FramingHelper.DiscoveryResponsePrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            string portStr = resp.Substring(FramingHelper.DiscoveryResponsePrefix.Length);
                            int port = int.TryParse(portStr, out int p) ? p : FramingHelper.DefaultTcpPort;
                            return new IPEndPoint(remoteEp.Address, port);
                        }
                    }
                }
                catch { }
                return new IPEndPoint(IPAddress.Loopback, FramingHelper.DefaultTcpPort);
            }).ConfigureAwait(false);
        }

        private bool ValidateServerCertificate(
            object sender,
            X509Certificate certificate,
            X509Chain chain,
            SslPolicyErrors sslPolicyErrors)
        {
            if (certificate == null) return false;
            string pin = NormalizeThumbprint(ConfiguredTlsThumbprint);
            if (pin.Length == 0 && AllowSelfSignedCert && sslPolicyErrors != SslPolicyErrors.None &&
                IPAddress.TryParse(ConfiguredServerIp, out var ip) && IPAddress.IsLoopback(ip) &&
                File.Exists(LocalServerCertificate.ThumbprintPath))
            {
                // Chỉ đọc dấu vân tay mà server cùng tài khoản Windows đã lưu cho kết nối cục bộ.
                pin = NormalizeThumbprint(File.ReadAllText(LocalServerCertificate.ThumbprintPath));
            }

            if (pin.Length != 0 && pin != NormalizeThumbprint(certificate.GetCertHashString())) return false;
            if (sslPolicyErrors == SslPolicyErrors.None) return true;
            if (!AllowSelfSignedCert || pin.Length == 0 || chain == null ||
                sslPolicyErrors != SslPolicyErrors.RemoteCertificateChainErrors ||
                chain.ChainElements.Count != 1) return false;

            // Chỉ bỏ qua việc gốc tự ký chưa được Windows tin cậy. Vẫn kiểm tra tên, hạn và mục đích sử dụng.
            foreach (var status in chain.ChainStatus)
                if (status.Status != X509ChainStatusFlags.UntrustedRoot) return false;
            return chain.ChainStatus.Length > 0;
        }

        private async Task<bool> EnsureConnectedAsync()
        {
            if (IsConnected) return true;

            var lifetime = _cts;
            await _connectLock.WaitAsync().ConfigureAwait(false);
            TcpClient newClient = null;
            Stream newStream = null;
            bool published = false;
            try
            {
                if (!ReferenceEquals(lifetime, _cts)) return false;
                if (IsConnected) return true;

                if (!string.IsNullOrWhiteSpace(ConfiguredServerIp))
                {
                    ServerHost = ConfiguredServerIp;
                    ServerPort = int.TryParse(ConfigurationManager.AppSettings["ServerPort"], out int cfgPort)
                        ? cfgPort
                        : FramingHelper.DefaultTcpPort;
                }
                else
                {
                    IPEndPoint ep = await DiscoverLanServerAsync(1000).ConfigureAwait(false);
                    ServerHost = ep.Address.ToString();
                    ServerPort = ep.Port;
                }

                newClient = new TcpClient();
                try
                {
                    newClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                }
                catch { }

                var connectTask = newClient.ConnectAsync(ServerHost, ServerPort);
                var finished = await Task.WhenAny(connectTask, Task.Delay(4000)).ConfigureAwait(false);
                if (finished != connectTask)
                {
                    newClient.Close();
                    return false;
                }
                await connectTask.ConfigureAwait(false);

                NetworkStream rawStream = newClient.GetStream();
                if (UseTls)
                {
                    string targetHost = string.IsNullOrWhiteSpace(ConfiguredTlsTargetHost) ? ServerHost : ConfiguredTlsTargetHost;
                    SslStream sslStream = new SslStream(
                        rawStream,
                        leaveInnerStreamOpen: false,
                        userCertificateValidationCallback: ValidateServerCertificate);
                    newStream = sslStream;

                    Task authTask = sslStream.AuthenticateAsClientAsync(
                        targetHost,
                        clientCertificates: null,
                        enabledSslProtocols: SslProtocols.Tls12,
                        checkCertificateRevocation: false);
                    Task authDone = await Task.WhenAny(authTask, Task.Delay(5000)).ConfigureAwait(false);
                    if (authDone != authTask)
                    {
                        sslStream.Dispose();
                        newClient.Close();
                        OnConnectionStateChanged?.Invoke(false, $"Hết thời gian bắt tay TLS ({ServerHost}:{ServerPort})");
                        return false;
                    }
                    await authTask.ConfigureAwait(false);
                }
                else
                {
                    newStream = rawStream;
                }

                AbortConnectionIfCurrent(_stream, "Đang kết nối lại tới CafeServer.");
                CancellationToken token;
                lock (_lifecycleLock)
                {
                    if (!ReferenceEquals(lifetime, _cts))
                    {
                        newStream.Dispose();
                        newClient.Close();
                        return false;
                    }
                    token = lifetime?.Token ?? CancellationToken.None;
                    _tcpClient = newClient;
                    _stream = newStream;
                    published = true;
                }

                Interlocked.Exchange(ref _lastActivityTicksUtc, DateTime.UtcNow.Ticks);
                _ = Task.Run(() => ReceiveLoopAsync(newClient, newStream, token));

                // Giữ _connectLock đến khi phiên sẵn sàng. Chỉ LOGIN_REQ đi trực tiếp.
                string savedUser;
                string savedPass;
                lock (_authLock)
                {
                    savedUser = _sessionUsername;
                    savedPass = _sessionPassword;
                }

                if (!string.IsNullOrWhiteSpace(savedUser) && savedPass != null)
                {
                    var reAuthRes = await SendRequestDirectAsync(
                        newStream, MsgType.LOGIN_REQ,
                        new { Username = savedUser, Password = savedPass }).ConfigureAwait(false);
                    if (!reAuthRes.Success) throw new ServerRequestException(reAuthRes);
                }

                lock (_lifecycleLock)
                {
                    if (!ReferenceEquals(_stream, newStream)) return false;
                    _readyStream = newStream;
                }
            }
            catch (Exception ex)
            {
                if (published)
                {
                    AbortConnectionIfCurrent(newStream, $"Lỗi kết nối ({ServerHost}:{ServerPort}): {ex.Message}");
                }
                else
                {
                    try { newStream?.Dispose(); } catch { }
                    try { newClient?.Close(); } catch { }
                    if (ex is AuthenticationException)
                        OnConnectionStateChanged?.Invoke(false, "TLS thất bại. Kiểm tra TlsTargetHost và TlsCertThumbprint của CafeServer.");
                }
                if (ex is ServerRequestException || ex is TimeoutException) throw;
                return false;
            }
            finally
            {
                _connectLock.Release();
            }

            if (!ReferenceEquals(_readyStream, newStream)) return false;
            OnConnectionStateChanged?.Invoke(true, $"Đã kết nối {TransportLabel} ({ServerHost}:{ServerPort})");
            return true;
        }

        private void FailAllPendingRequests(string message)
        {
            foreach (var kv in _pendingRequests)
            {
                if (_pendingRequests.TryRemove(kv.Key, out var tcs))
                    tcs.TrySetException(new IOException(message));
            }
        }

        private void AbortConnectionIfCurrent(Stream stream, string statusMessage)
        {
            TcpClient client;
            lock (_lifecycleLock)
            {
                if (stream == null || !ReferenceEquals(_stream, stream)) return;
                client = _tcpClient;
                _readyStream = null;
                ResetHeartbeat();
                _stream = null;
                _tcpClient = null;
                FailAllPendingRequests("Mất kết nối tới CafeServer.");
            }

            try { stream?.Dispose(); } catch { }
            try { client?.Close(); } catch { }

            OnConnectionStateChanged?.Invoke(false, statusMessage);
        }

        private async Task MaintainConnectionLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!IsConnected)
                    {
                        await EnsureConnectedAsync().ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch { }
                await Task.Delay(3000, token).ConfigureAwait(false);
            }
        }

        private async Task HeartbeatLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(10000, token).ConfigureAwait(false);
                    var currentStream = _readyStream;
                    if (currentStream == null) continue;

                    // Nếu quá 30s không nhận bất kỳ gói nào (kể cả PONG) -> coi như mất mạng ngầm (half-open)
                    long lastTicks = Interlocked.Read(ref _lastActivityTicksUtc);
                    if (DateTime.UtcNow - new DateTime(lastTicks, DateTimeKind.Utc) > TimeSpan.FromSeconds(30))
                    {
                        AbortConnectionIfCurrent(currentStream, "Hết thời gian Heartbeat (30s) - Đang kết nối lại...");
                        continue;
                    }

                    try
                    {
                        await SendPacketInternalAsync(currentStream, new PacketMessage { Type = MsgType.PING }).ConfigureAwait(false);
                    }
                    catch
                    {
                        AbortConnectionIfCurrent(currentStream, "Lỗi gửi Heartbeat PING - Đang kết nối lại...");
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch { }
            }
        }

        private async Task SendPacketInternalAsync(Stream stream, PacketMessage packet)
        {
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                // Không chuyển lệnh đã xếp hàng của phiên cũ sang phiên kết nối mới.
                if (stream == null || !ReferenceEquals(stream, _stream))
                    throw new IOException("Chưa kết nối tới CafeServer.");
                if (packet.Type == MsgType.PING)
                {
                    lock (_lifecycleLock)
                    {
                        if (!ReferenceEquals(stream, _readyStream)) return;
                        if (_pingRequestId != null) _lastHeartbeatMs = null;
                        _pingRequestId = packet.RequestId;
                        _heartbeatTimer.Restart();
                    }
                }
                await FramingHelper.SendPacketAsync(stream, packet).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObjectDisposedException || ex is SocketException)
            {
                throw new IOException("Mất kết nối khi gửi dữ liệu đến CafeServer.", ex);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task ReceiveLoopAsync(TcpClient client, Stream stream, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested && client.Connected)
                {
                    PacketMessage packet = await FramingHelper.ReceivePacketAsync(stream).ConfigureAwait(false);
                    if (packet == null) break; // Server đóng kết nối gọn (TCP FIN)

                    Interlocked.Exchange(ref _lastActivityTicksUtc, DateTime.UtcNow.Ticks);
                    if (packet.Type == MsgType.PONG)
                    {
                        lock (_lifecycleLock)
                        {
                            if (ReferenceEquals(stream, _readyStream) &&
                                _pingRequestId != null && packet.RequestId == _pingRequestId)
                            {
                                _heartbeatTimer.Stop();
                                _lastHeartbeatMs = packet.Success ? _heartbeatTimer.ElapsedMilliseconds : (long?)null;
                                _pingRequestId = null;
                            }
                        }
                    }

                    // Nếu là phản hồi của 1 Request đang chờ -> trả về đúng TaskCompletionSource
                    if (!string.IsNullOrEmpty(packet.RequestId) &&
                        _pendingRequests.TryRemove(packet.RequestId, out var tcs))
                    {
                        tcs.TrySetResult(packet);
                        continue;
                    }
                    // PONG của heartbeat nền không có tác vụ chờ và không phải sự kiện broadcast.
                    if (packet.Type == MsgType.PONG) continue;

                    // Nếu là gói Server Broadcast (Realtime Push)
                    if (packet.Type == MsgType.CHAT_MESSAGE)
                    {
                        lock (ChatHistory)
                        {
                            try
                            {
                                var obj = JObject.Parse(packet.PayloadJson);
                                ChatHistory.Add(obj["Text"]?.ToString() ?? packet.PayloadJson);
                            }
                            catch { ChatHistory.Add(packet.PayloadJson); }
                        }
                    }

                    OnServerEventReceived?.Invoke(packet.Type, packet.PayloadJson);
                }
            }
            catch { }
            finally
            {
                AbortConnectionIfCurrent(stream, "Mất kết nối TCP - Đang kết nối lại...");
            }
        }

        // Hàm gửi Request chuẩn Protocol và chờ phản hồi theo RequestId
        public async Task<PacketMessage> SendRequestAsync(MsgType type, object payload = null, int timeoutMs = 8000)
        {
            if (!await EnsureConnectedAsync().ConfigureAwait(false))
                throw new IOException($"Không kết nối được tới CafeServer ({ServerHost}:{ServerPort}).");

            return await SendRequestDirectAsync(_readyStream, type, payload, timeoutMs).ConfigureAwait(false);
        }

        private async Task<PacketMessage> SendRequestDirectAsync(Stream stream, MsgType type, object payload = null, int timeoutMs = 8000)
        {
            var req = new PacketMessage
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Type = type,
                PayloadJson = payload == null ? "{}" : JsonConvert.SerializeObject(payload)
            };

            var tcs = new TaskCompletionSource<PacketMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingRequests[req.RequestId] = tcs;

            try
            {
                await SendPacketInternalAsync(stream, req).ConfigureAwait(false);
                var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
                if (completed != tcs.Task)
                    throw new TimeoutException($"Server không phản hồi yêu cầu {type} sau {timeoutMs / 1000}s.");

                return await tcs.Task.ConfigureAwait(false);
            }
            catch (IOException)
            {
                _pendingRequests.TryRemove(req.RequestId, out _);
                AbortConnectionIfCurrent(stream, "Mất kết nối khi gửi yêu cầu tới CafeServer.");
                throw;
            }
            finally
            {
                _pendingRequests.TryRemove(req.RequestId, out _);
            }
        }

        private static T DeserializeOrThrow<T>(PacketMessage res)
        {
            if (!res.Success) throw new ServerRequestException(res);
            return JsonConvert.DeserializeObject<T>(res.PayloadJson);
        }

        // ==================== API AUTH (CHO FrmAuth) ====================

        public async Task<UserDTO> LoginAsync(string username, string password)
        {
            var res = await SendRequestAsync(MsgType.LOGIN_REQ, new { Username = username, Password = password }).ConfigureAwait(false);
            if (!res.Success) return null;
            var user = JsonConvert.DeserializeObject<UserDTO>(res.PayloadJson);
            if (user != null)
            {
                lock (_authLock)
                {
                    _sessionUsername = username;
                    _sessionPassword = password;
                }
            }
            return user;
        }

        // ==================== API NHÂN SỰ & QUÊN MẬT KHẨU (CHO FrmAuth) ====================

        public async Task<DataTable> GetAllUsersAsync()
        {
            var res = await SendRequestAsync(MsgType.GET_USERS_REQ).ConfigureAwait(false);
            var users = DeserializeOrThrow<List<UserDTO>>(res) ?? new List<UserDTO>();

            DataTable dt = new DataTable();
            dt.Columns.Add("UserId", typeof(int));
            dt.Columns.Add("Mã NV", typeof(int));
            dt.Columns.Add("Tài khoản", typeof(string));
            dt.Columns.Add("Họ và tên", typeof(string));
            dt.Columns.Add("Quyền hạn", typeof(string));
            dt.Columns.Add("Gmail liên kết", typeof(string));
            dt.Columns.Add("Đang hoạt động", typeof(bool));

            foreach (var u in users)
            {
                dt.Rows.Add(
                    u.UserId,
                    u.DisplayOrderId,
                    u.Username ?? "",
                    u.FullName ?? "",
                    u.Role ?? "",
                    u.Email ?? "",
                    u.IsActive);
            }
            return dt;
        }

        public async Task<bool> DeleteUserAsync(int userId)
        {
            var res = await SendRequestAsync(MsgType.DELETE_USER_REQ, new { UserId = userId }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Deleted"]?.Value<bool>() ?? false;
        }

        public async Task<bool> ToggleUserActiveStatusAsync(int userId, bool currentStatus)
        {
            var res = await SendRequestAsync(MsgType.TOGGLE_USER_REQ, new { UserId = userId, CurrentStatus = currentStatus }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Toggled"]?.Value<bool>() ?? false;
        }

        public async Task<bool> SendAdminCreateUserOtpAsync(string username, string email)
        {
            var res = await SendRequestAsync(
                MsgType.ADMIN_SEND_CREATE_OTP_REQ,
                new { Username = username, Email = email },
                timeoutMs: 15000).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Sent"]?.Value<bool>() ?? true;
        }

        public async Task<bool> CreateUserByAdminAsync(string username, string password, string fullName, string role, string email, string otp)
        {
            var res = await SendRequestAsync(
                MsgType.ADMIN_CREATE_USER_REQ,
                new
                {
                    Username = username,
                    Password = password,
                    FullName = fullName,
                    Role = role,
                    Email = email,
                    Otp = otp
                }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Created"]?.Value<bool>() ?? false;
        }

        public async Task<bool> SendForgotOtpAsync(string email)
        {
            var res = await SendRequestAsync(
                MsgType.FORGOT_SEND_OTP_REQ,
                new { Email = email },
                timeoutMs: 15000).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Sent"]?.Value<bool>() ?? true;
        }

        public async Task<bool> ResetPasswordByOtpAsync(string email, string otp, string newPassword)
        {
            var res = await SendRequestAsync(
                MsgType.FORGOT_RESET_PASS_REQ,
                new { Email = email, Otp = otp, NewPassword = newPassword }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Updated"]?.Value<bool>() ?? false;
        }

        // ==================== API THỰC ĐƠN & DANH MỤC (CHO FrmMenuManager) ====================

        public async Task<DataTable> GetAllCategoriesAsync()
        {
            var res = await SendRequestAsync(MsgType.GET_CATEGORIES_REQ).ConfigureAwait(false);
            var categories = DeserializeOrThrow<List<CategoryDTO>>(res) ?? new List<CategoryDTO>();

            DataTable dt = new DataTable();
            dt.Columns.Add("CategoryId", typeof(int));
            dt.Columns.Add("CategoryName", typeof(string));

            foreach (var c in categories)
                dt.Rows.Add(c.CategoryId, c.CategoryName ?? "");
            return dt;
        }

        public async Task<bool> AddCategoryAsync(string categoryName)
        {
            var res = await SendRequestAsync(MsgType.ADD_CATEGORY_REQ, new { CategoryName = categoryName }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Added"]?.Value<bool>() ?? false;
        }

        public async Task<DataTable> GetProductsForManagerAsync(int categoryId = 0, string keyword = "")
        {
            var res = await SendRequestAsync(
                MsgType.GET_ALL_PRODUCTS_REQ,
                new { CategoryId = categoryId, Keyword = keyword ?? "" }).ConfigureAwait(false);
            var products = DeserializeOrThrow<List<ProductDTO>>(res) ?? new List<ProductDTO>();

            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("ProductId", typeof(int));
            dt.Columns.Add("CategoryId", typeof(int));
            dt.Columns.Add("Tên món nước", typeof(string));
            dt.Columns.Add("Danh mục", typeof(string));
            dt.Columns.Add("Đơn giá (VNĐ)", typeof(decimal));
            dt.Columns.Add("Đang bán", typeof(bool));
            dt.Columns.Add("ImagePath", typeof(string));

            foreach (var p in products)
            {
                dt.Rows.Add(
                    p.STT,
                    p.ProductId,
                    p.CategoryId,
                    p.ProductName ?? "",
                    p.CategoryName ?? "",
                    p.Price,
                    p.IsActive,
                    p.ImagePath ?? "");
            }
            return dt;
        }

        public async Task<bool> InsertProductAsync(int categoryId, string productName, decimal price, string imagePath, bool isActive)
        {
            var res = await SendRequestAsync(
                MsgType.INSERT_PRODUCT_REQ,
                new
                {
                    CategoryId = categoryId,
                    ProductName = productName,
                    Price = price,
                    ImagePath = imagePath ?? "",
                    IsActive = isActive
                }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Inserted"]?.Value<bool>() ?? false;
        }

        public async Task<bool> UpdateProductAsync(int productId, int categoryId, string productName, decimal price, string imagePath, bool isActive)
        {
            var res = await SendRequestAsync(
                MsgType.UPDATE_PRODUCT_REQ,
                new
                {
                    ProductId = productId,
                    CategoryId = categoryId,
                    ProductName = productName,
                    Price = price,
                    ImagePath = imagePath ?? "",
                    IsActive = isActive
                }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Updated"]?.Value<bool>() ?? false;
        }

        public async Task<bool> ToggleProductStatusAsync(int productId, bool currentStatus)
        {
            var res = await SendRequestAsync(
                MsgType.TOGGLE_PRODUCT_REQ,
                new { ProductId = productId, CurrentStatus = currentStatus }).ConfigureAwait(false);
            if (!res.Success) throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            return JObject.Parse(res.PayloadJson)["Toggled"]?.Value<bool>() ?? false;
        }

        public async Task<(bool Deleted, bool InUse, string Message)> DeleteProductAsync(int productId)
        {
            var res = await SendRequestAsync(MsgType.DELETE_PRODUCT_REQ, new { ProductId = productId }).ConfigureAwait(false);
            if (!res.Success && string.Equals(res.ErrorCode, "PRODUCT_IN_USE", StringComparison.OrdinalIgnoreCase))
            {
                return (false, true, res.Message ?? "");
            }
            if (!res.Success)
            {
                throw new Exception(string.IsNullOrWhiteSpace(res.Message) ? res.ErrorCode : res.Message);
            }
            bool deleted = JObject.Parse(res.PayloadJson)["Deleted"]?.Value<bool>() ?? false;
            return (deleted, false, res.Message ?? "");
        }

        // ==================== API POS & KDS (TƯƠNG THÍCH FrmMainPOS / FrmKDS) ====================
        // ==================== API ASYNC CHUẨN (KHỬ ĐƠ UI) ====================

        public async Task<List<TableDTO>> GetAllTablesAsync()
        {
            var res = await SendRequestAsync(MsgType.GET_TABLES_REQ).ConfigureAwait(false);
            return DeserializeOrThrow<List<TableDTO>>(res);
        }

        public async Task<List<ProductDTO>> GetActiveProductsAsync()
        {
            var res = await SendRequestAsync(MsgType.GET_ACTIVE_PRODUCTS_REQ).ConfigureAwait(false);
            return DeserializeOrThrow<List<ProductDTO>>(res);
        }

        public async Task<DataTable> GetBillDetailsByTableAsync(int tableId)
        {
            var res = await SendRequestAsync(MsgType.GET_BILL_DETAILS_REQ, new { TableId = tableId }).ConfigureAwait(false);
            return BuildBillTable(DeserializeOrThrow<List<OrderItemDTO>>(res));
        }

        private static DataTable BuildBillTable(List<OrderItemDTO> items)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("BillDetailId", typeof(int));
            dt.Columns.Add("Tên món", typeof(string));
            dt.Columns.Add("SL", typeof(int));
            dt.Columns.Add("Đơn giá", typeof(decimal));
            dt.Columns.Add("Thành tiền", typeof(decimal));
            dt.Columns.Add("Trạng thái", typeof(string));
            dt.Columns.Add("Ghi chú", typeof(string));
            dt.Columns.Add("BillId", typeof(int));

            foreach (var it in items)
                dt.Rows.Add(it.BillDetailId, it.ProductName, it.Quantity, it.UnitPrice, it.SubTotal, it.KitchenStatus, it.Note ?? "", it.BillId);
            return dt;
        }

        public async Task<ManagerVerifyResponseDTO> VerifyManagerAccountAsync(string username, string password)
        {
            var res = await SendRequestAsync(MsgType.VERIFY_MANAGER_REQ, new { Username = username, Password = password }).ConfigureAwait(false);
            return DeserializeOrThrow<ManagerVerifyResponseDTO>(res);
        }

        public async Task<DataTable> GetPendingKitchenItemsAsync()
        {
            var res = await SendRequestAsync(MsgType.GET_PENDING_KDS_REQ).ConfigureAwait(false);
            var items = DeserializeOrThrow<List<KitchenItemDTO>>(res);

            DataTable dt = new DataTable();
            dt.Columns.Add("Mã", typeof(int));
            dt.Columns.Add("Bàn / Đơn", typeof(string));
            dt.Columns.Add("Tên món cần pha", typeof(string));
            dt.Columns.Add("Số lượng", typeof(int));
            dt.Columns.Add("Giờ gọi", typeof(string));
            dt.Columns.Add("Trạng thái", typeof(string));
            dt.Columns.Add("Ghi chú", typeof(string));

            foreach (var it in items)
                dt.Rows.Add(it.BillDetailId, it.TableName, it.ProductName, it.Quantity, it.OrderTime, it.KitchenStatus, it.Note ?? "");
            return dt;
        }
        public async Task<OfflineSyncResponseDTO> SyncOfflineTransactionAsync(OfflineBillSyncDTO tx)
        {
            var res = await SendRequestAsync(MsgType.SYNC_OFFLINE_TX_REQ, tx).ConfigureAwait(false);
            return DeserializeOrThrow<OfflineSyncResponseDTO>(res);
        }

        public List<TableDTO> GetAllTables()
        {
            var res = Task.Run(() => SendRequestAsync(MsgType.GET_TABLES_REQ)).GetAwaiter().GetResult();
            return DeserializeOrThrow<List<TableDTO>>(res);
        }

        public List<ProductDTO> GetActiveProducts()
        {
            var res = Task.Run(() => SendRequestAsync(MsgType.GET_ACTIVE_PRODUCTS_REQ)).GetAwaiter().GetResult();
            return DeserializeOrThrow<List<ProductDTO>>(res);
        }

        public DataTable GetBillDetailsByTable(int tableId)
        {
            var res = Task.Run(() => SendRequestAsync(MsgType.GET_BILL_DETAILS_REQ, new { TableId = tableId })).GetAwaiter().GetResult();
            return BuildBillTable(DeserializeOrThrow<List<OrderItemDTO>>(res));
        }

        public bool VerifyManagerAccount(string username, string password, out string managerFullName)
        {
            var res = Task.Run(() => SendRequestAsync(MsgType.VERIFY_MANAGER_REQ, new { Username = username, Password = password })).GetAwaiter().GetResult();
            var dto = DeserializeOrThrow<ManagerVerifyResponseDTO>(res);
            managerFullName = dto.ManagerFullName ?? "";
            return dto.IsApproved;
        }

        public async Task AddItemToTableAsync(int tableId, int productId, int quantity, string note = "")
        {
            var res = await SendRequestAsync(MsgType.ADD_ITEM_REQ, new { TableId = tableId, ProductId = productId, Quantity = quantity, Note = note ?? "" }).ConfigureAwait(false);
            if (!res.Success) throw new ServerRequestException(res);
        }

        public async Task<int> SendTableOrderToKitchenAsync(int tableId, string tableName)
        {
            var res = await SendRequestAsync(MsgType.SEND_KITCHEN_REQ, new { TableId = tableId }).ConfigureAwait(false);
            if (!res.Success) throw new ServerRequestException(res);
            int count = JObject.Parse(res.PayloadJson)["SentCount"]?.Value<int>() ?? 0;
            if (count > 0)
                await SendChatAsync($"[Quầy Thu Ngân]: Đã gửi {count} món của {tableName} xuống Quầy Pha Chế!").ConfigureAwait(false);
            return count;
        }

        public async Task RemoveBillDetailItemAsync(RemoveQuantityRequestDTO request, string tableName,
            string itemName, string managerName)
        {
            // Không thử lại bằng REMOVE_ITEM_REQ: server cũ sẽ xóa cả dòng.
            var res = await SendRequestAsync(MsgType.REMOVE_QUANTITY_REQ, request).ConfigureAwait(false);
            if (!res.Success) throw new ServerRequestException(res);
            if (request.KitchenStatus != PosBillRules.DraftStatus)
                await SendChatAsync($"⚠️ [HỦY MÓN] {tableName} | {itemName} | Hủy {request.Quantity}/{request.ExpectedQuantity}, còn {request.ExpectedQuantity - request.Quantity} | Duyệt: {managerName}").ConfigureAwait(false);
        }

        public async Task MoveToEmptyTableAsync(int sourceTableId, int targetTableId)
        {
            var res = await SendRequestAsync(MsgType.MOVE_TABLE_REQ, new { SourceTableId = sourceTableId, TargetTableId = targetTableId }).ConfigureAwait(false);
            if (!res.Success) throw new ServerRequestException(res);
        }

        public async Task MergeOccupiedTablesAsync(int sourceTableId, int targetTableId)
        {
            var res = await SendRequestAsync(MsgType.MERGE_TABLE_REQ, new { SourceTableId = sourceTableId, TargetTableId = targetTableId }).ConfigureAwait(false);
            if (!res.Success) throw new ServerRequestException(res);
        }

        public async Task<CheckoutResponseDTO> CheckoutTableAsync(int tableId, string tableName,
            int discountPercent, string paymentMethod, DataTable expected)
        {
            int billId = (int)expected.Rows[0]["BillId"];
            if (billId <= 0)
                throw new InvalidOperationException("Máy chủ chưa trả mã hóa đơn. Vui lòng cập nhật CafeServer trước khi thanh toán.");

            var items = new List<CheckoutItemDTO>();
            foreach (DataRow row in expected.Rows)
                items.Add(new CheckoutItemDTO
                {
                    BillDetailId = (int)row["BillDetailId"],
                    Quantity = (int)row["SL"],
                    UnitPrice = (decimal)row["Đơn giá"]
                });

            var res = await SendRequestAsync(MsgType.CHECKOUT_REQ, new CheckoutRequestDTO
            {
                TableId = tableId,
                BillId = billId,
                DiscountPercent = discountPercent,
                PaymentMethod = paymentMethod,
                ExpectedItems = items
            }).ConfigureAwait(false);
            var dto = DeserializeOrThrow<CheckoutResponseDTO>(res);
            if (dto.IsSuccess)
                await SendChatAsync($"💰 [THANH TOÁN] {tableName}: +{dto.FinalAmount:N0} VNĐ ({paymentMethod})").ConfigureAwait(false);
            return dto;
        }

        public async Task<Bitmap> GetVietQrBitmapAsync(decimal amount, string tableName)
        {
            var res = await SendRequestAsync(MsgType.GET_VIETQR_REQ, new { Amount = amount, TableName = tableName }, 15000).ConfigureAwait(false);
            var dto = DeserializeOrThrow<QrResponseDTO>(res);
            byte[] bytes = Convert.FromBase64String(dto.Base64Png);
            using (MemoryStream ms = new MemoryStream(bytes))
            using (Image img = Image.FromStream(ms))
                return new Bitmap(img);
        }

        public DataTable GetPendingKitchenItems()
        {
            var res = Task.Run(() => SendRequestAsync(MsgType.GET_PENDING_KDS_REQ)).GetAwaiter().GetResult();
            var items = DeserializeOrThrow<List<KitchenItemDTO>>(res);

            DataTable dt = new DataTable();
            dt.Columns.Add("Mã", typeof(int));
            dt.Columns.Add("Bàn / Đơn", typeof(string));
            dt.Columns.Add("Tên món cần pha", typeof(string));
            dt.Columns.Add("Số lượng", typeof(int));
            dt.Columns.Add("Giờ gọi", typeof(string));
            dt.Columns.Add("Trạng thái", typeof(string));
            dt.Columns.Add("Ghi chú", typeof(string));

            foreach (var it in items)
                dt.Rows.Add(it.BillDetailId, it.TableName, it.ProductName, it.Quantity, it.OrderTime, it.KitchenStatus, it.Note ?? "");
            return dt;
        }

        public async Task MarkKitchenItemDoneAsync(int billDetailId, string tableName, string productName)
        {
            var res = await SendRequestAsync(MsgType.KDS_COMPLETE_ITEM_REQ, new { BillDetailId = billDetailId }).ConfigureAwait(false);
            if (!res.Success) throw new ServerRequestException(res);
            await SendChatAsync($"✅ [Quầy Pha Chế]: Đã làm xong [{productName}] cho [{tableName}]!").ConfigureAwait(false);
        }

        public async Task SendChatAsync(string text)
        {
            try { await SendRequestAsync(MsgType.CHAT_MESSAGE, new { Text = text }).ConfigureAwait(false); }
            catch { }
        }

        public void ShowInAppChatAndStatsDialog(Form parentForm, string currentRoleName = "Nhân viên")
        {
            if (_activeChatForm != null && !_activeChatForm.IsDisposed)
            {
                _activeChatForm.BringToFront();
                return;
            }

            Form f = new Form { Text = $"Chat nội bộ ({ServerHost}:{ServerPort})", Size = new Size(560, 440), StartPosition = FormStartPosition.CenterParent };
            _activeChatForm = f;

            RichTextBox rtb = new RichTextBox { Location = new Point(12, 12), Size = new Size(520, 330), ReadOnly = true };
            TextBox txt = new TextBox { Location = new Point(12, 355), Size = new Size(410, 30) };
            Button btn = new Button { Text = "Gửi", Location = new Point(430, 353), Size = new Size(102, 32) };

            Action refresh = () =>
            {
                lock (ChatHistory) rtb.Text = string.Join(Environment.NewLine, ChatHistory);
                rtb.SelectionStart = rtb.Text.Length;
                rtb.ScrollToCaret();
            };

            Action<MsgType, string> onEvt = (t, p) =>
            {
                if (t == MsgType.CHAT_MESSAGE && !f.IsDisposed && f.IsHandleCreated)
                    f.BeginInvoke(new Action(refresh));
            };

            OnServerEventReceived += onEvt;
            f.FormClosing += (s, e) => OnServerEventReceived -= onEvt;
            btn.Click += async (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(txt.Text)) return;
                string msg = $"[{currentRoleName} - {DateTime.Now:HH:mm}]: {txt.Text.Trim()}";
                txt.Clear();
                await SendChatAsync(msg);
            };


            // Cho phép bấm phím Enter để gửi tin nhắn luôn (tắt tiếng "bíp" mặc định của Windows)
            txt.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    btn.PerformClick();
                }
            };


            f.Controls.AddRange(new Control[] { rtb, txt, btn });
            refresh();
            f.Show(parentForm);
        }
    }
}
