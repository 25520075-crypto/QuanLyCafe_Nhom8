# Kế hoạch Kiểm thử Hồi quy & Rớt mạng (Task 42 — Duy Anh)

> Môi trường mục tiêu: Bản **Thin Client + TLS 1.2** trên cổng TCP `9000` (Azure VM `20.6.131.22:9000` hoặc LAN + UDP Discovery `9001`).

## 1. Các lỗi mạng đã rà soát & khắc phục trong Task 39/42

| Vị trí | Vấn đề phát hiện | Cách khắc phục đã áp dụng |
| :--- | :--- | :--- |
| `QuanLyCafe_Nhom8/Services/NetworkClient.cs` | **Race condition trong `ReceiveLoopAsync`**: khi reconnect mở socket mới, vòng đọc cũ kết thúc trễ ở `finally` có thể đóng nhầm `_tcpClient` và set `_stream = null` của kết nối mới. | Truyền cặp cục bộ `(client, stream)` vào `ReceiveLoopAsync`; chỉ dọn state/hủy `_pendingRequests`/bắn sự kiện mất kết nối khi `ReferenceEquals(_stream, stream)`. |
| `QuanLyCafe_Nhom8/Services/NetworkClient.cs` | **Heartbeat 10s không phát hiện mất mạng ngầm (half-open)**: gửi `PING` nhưng bỏ qua exception và không kiểm tra có nhận `PONG` hay không. | Theo dõi `_lastActivityTicksUtc` (cập nhật mỗi khi nhận gói hợp lệ kể cả `PONG`); quá `30s` không nhận phản hồi hoặc gửi `PING` lỗi sẽ chủ động đóng socket hiện tại để vòng reconnect `3s` nối lại. |
| `QuanLyCafe_Nhom8/Services/NetworkClient.cs` | **Thiếu đóng kết nối gọn (`TCP FIN`) khi thoát app**: không có hàm `Stop()`. | Bổ sung `Stop()` (hủy `CancellationTokenSource`, hủy `_pendingRequests`, dispose `Stream`/`TcpClient`) và đăng ký `Application.ApplicationExit` trong `Start()`. |
| `CafeServer/Program.cs` | Chưa gọi `Dispose()` cho `activeStream` khi đóng `SslStream` và chưa bật TCP `KeepAlive`. | Bật `SocketOptionName.KeepAlive`, giới hạn timeout bắt tay TLS `5s` và `Dispose()` `activeStream` trong `finally`. |
| `Protocol/PacketProtocol.cs` | `FramingHelper` ràng buộc cứng `NetworkStream`. | Chuyển sang `System.IO.Stream` (giữ nguyên `.ConfigureAwait(false)` toàn bộ). |

### Lưu ý kỹ thuật ngoài phạm vi Task 39/42 (để phối hợp nhóm trước Feature Freeze)
- **Task 38 (Tuấn Anh)**: `MenuProxyService.cs` và `UserProxyService.cs` hiện vẫn đặt `UseNetworkClient = false`; `FrmAuth.cs` và `FrmMenuManager.cs` còn gọi trực tiếp `UserDAL` / `MenuDAL`. Cần hoàn tất trước khi chạy hồi quy **Thin Client 100%** trên máy trắng không cài SQL Server.
- **Task 40 (Việt Hưng)**: `FrmStatistics.cs` còn gọi `DatabaseHelper.ExecuteQuery` trực tiếp (dòng 192 & 361).
- **Cải tiến nhỏ gợi ý cho `CafeServer/Program.cs`**: `BroadcastAsync` hiện `await` tuần tự từng client; nếu một client kẹt mạng có thể làm trễ thông báo sang client khác.
- **Cải tiến nhỏ gợi ý cho `FrmKDS.cs`**: `OnTcpConnectionChanged` và `btnRefresh.Click` đang gọi `LoadPendingOrders()` đồng bộ trên UI thread; có thể chuyển sang `Task.Run` sau khi chốt Task 38/40.

---

## 2. Bộ lọc Wireshark dùng cho kiểm thử & bảo vệ

| Luồng | Bộ lọc Wireshark | Dấu hiệu cần quan sát |
| :--- | :--- | :--- |
| UDP Discovery (LAN) | `udp.port == 9001` | Gói broadcast `255.255.255.255:9001` chứa `DISCOVER_COFFEE_FEFA_SERVER` và phản hồi `COFFEE_FEFA_SERVER_OK\|9000`. |
| TCP / TLS ứng dụng | `tcp.port == 9000` | Bắt tay TCP 3 bước (`SYN`, `SYN-ACK`, `ACK`), bắt tay `TLSv1.2 Client Hello / Server Hello`, dữ liệu sau đó là `Application Data` (không đọc trộm được JSON khi bật TLS). |
| Gmail SMTP (OTP) | `tcp.port == 587` | Kết nối `smtp.gmail.com:587` + `STARTTLS` khi gửi OTP. |
| VietQR API v2 (HTTPS) | `tcp.port == 443` | Lưu lượng TLS từ `CafeServer` tới `img.vietqr.io` (hoặc `api.qrserver.com` dự phòng). |

---

## 3. Bảng 5 Testcase Mạng + Kịch bản FIN/RST & TLS

| Mã TC | Kịch bản | Thao tác thực hiện | Kết quả mong đợi | Bộ lọc Wireshark | Thực tế / Độ trễ | Trạng thái |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **TC-01** | **UDP Discovery LAN (9001)** | Để `ServerIp` rỗng (`App.config.lan.example`), chạy `CafeServer` và mở Client cùng mạng LAN. | Client tự tìm thấy IP Server trong `~1.2s`, Console Server in `[UDP] Phản hồi dò tìm Server...`, Client kết nối TCP `9000` thành công. | `udp.port == 9001` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |
| **TC-02** | **4-Byte Length-Prefix Framing** | Mở 2 Client (POS + KDS), bấm thêm món & gửi pha chế liên tục 10–20 lần nhanh (hoặc gửi tin chat dài / ảnh VietQR Base64 lớn). | Không xảy ra dính gói (sticky) hoặc đứt gói (fragmentation), JSON giải mã đúng, không ném lỗi `Header độ dài gói không hợp lệ`. | `tcp.port == 9000` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |
| **TC-03** | **KDS Realtime 2 chiều & Broadcast** | Máy POS bấm `GỬI PHA CHẾ`; máy KDS nhận đơn và bấm `✔ HOÀN THÀNH`. | KDS hiện món mới và phát âm thanh `< 1s` (`KDS_NEW_ORDER`); POS cập nhật trạng thái bàn và nhận tin chat (`KDS_ITEM_DONE`). | `tcp.port == 9000` | `[ĐIỀN ĐỘ TRỄ ms]` | `[ ] Pass / [ ] Fail` |
| **TC-04** | **RBAC & Khóa đồng thời `_tableLocks` (Min→Max)** | (a) Tài khoản `Staff` gửi thao tác quản trị (VD `STATS_REVENUE_REQ` / `ADD_CATEGORY_REQ`); (b) 2 máy POS cùng chuyển/gộp chéo 2 bàn (`B1→B2` và `B2→B1`). | (a) Server trả `PERMISSION_DENIED`; (b) không Deadlock, một máy nhận `TABLE_BUSY` nếu vượt quá timeout `500ms`. | `tcp.port == 9000` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |
| **TC-05** | **TLS 1.2 trên TCP 9000 & Chống lộ dữ liệu** | Bật `CAFE_TLS_ENABLED=true` trên Server + `UseTls=true` trên Client (ghim `TlsCertThumbprint`). Đăng nhập và gửi tin chat. | Console Server in `[TLS] Bắt tay thành công... (Tls12, ...)`; Wireshark chỉ thấy `Application Data` mã hóa, **không** thấy chuỗi JSON hay mật khẩu/tên món dạng plaintext. | `tcp.port == 9000` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |
| **TC-06** | **TCP FIN (Đóng app gọn gàng)** | Khi đang kết nối, tắt hẳn cửa sổ Client (thoát ứng dụng). | `NetworkClient.Stop()` đóng stream gọn; Wireshark thấy gói `FIN, ACK`; Console Server in `[-] Đã ngắt kết nối: ...` (không báo exception treo). | `tcp.port == 9000 && (tcp.flags.fin == 1)` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |
| **TC-07** | **TCP RST / Tắt Server đột ngột** | Đang mở POS & KDS thì tắt nóng `CafeServer.exe` (Ctrl+C hoặc đóng cửa sổ), chờ `3–5s`, rồi bật lại `CafeServer.exe`. | Pending request bị hủy sạch (`IOException`, không treo UI); KDS đổi trạng thái cam `Mất kết nối TCP - Đang kết nối lại...`; khi Server lên lại, Client tự nối lại trong `~3s` và đồng bộ danh sách KDS. | `tcp.port == 9000 && (tcp.flags.reset == 1)` | `[ĐIỀN THỜI GIAN RECONNECT]` | `[ ] Pass / [ ] Fail` |
| **TC-08** | **Rớt Wi-Fi / Half-open & Heartbeat 10s** | Ngắt Wi-Fi/mạng hoặc chặn firewall chiều về trong `35s`, sau đó mở lại mạng. | Quá `30s` không nhận `PONG`, Heartbeat loop tự hủy socket cũ; khi có mạng trở lại, Client tự reconnect và hoạt động bình thường. | `tcp.port == 9000` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |
| **TC-09** | **Azure VM ↔ LAN & Thin Client máy trắng** | Đổi `QuanLyCafe_Nhom8.exe.config` giữa bản Azure (`20.6.131.22:9000`) và bản LAN (`ServerIp=""`); chạy trên máy không cài SQL Server *(sau khi xong Task 38 & 40)*. | Cả 5 màn hình (`FrmAuth`, `FrmMainPOS`, `FrmKDS`, `FrmMenuManager`, `FrmStatistics`) chạy đủ mà không cần SQL Server cục bộ. | `tcp.port == 9000` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |
| **TC-10** | **So sánh sai chứng chỉ TLS (Negative test)** | Sửa sai 1 ký tự trong `TlsCertThumbprint` trên Client khi `AllowSelfSignedCert=true`. | Client từ chối bắt tay TLS, không gửi gói `LOGIN_REQ` xuống đường truyền. | `tcp.port == 9000` | `[ĐIỀN KẾT QUẢ]` | `[ ] Pass / [ ] Fail` |

## 4. Quy trình chạy & lưu minh chứng cho Task 43 / Báo cáo
1. Lưu file bắt gói Wireshark vào thư mục báo cáo ngoài Git (VD: `captures/tc01_udp_discovery.pcapng`, `captures/tc05_tls12.pcapng`, `captures/tc06_tc07_fin_rst.pcapng`).
2. Chụp ảnh Console log của `CafeServer` hiển thị `[TLS]`, `[UDP]`, `[TCP]`, `[AUTH]`, `[SQL]`, `[+]`, `[-]`.
3. Chuyển các mục `Pass/Fail` phía trên sang bảng kết quả chính thức của nhóm sau khi đã chạy thật.
