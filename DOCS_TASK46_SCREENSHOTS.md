# Checklist 5 Ảnh Màn hình Thật cho Slide 2–3 (Task 46 — Duy Anh)

> Đóng gói bằng lệnh: `powershell -ExecutionPolicy Bypass -File .\scripts\package-client.ps1`
> Thư mục kết quả: `dist/CafeClient_Azure` và `dist/CafeClient_LAN` (đã có trong `.gitignore`, không đẩy lên Git).

Sau khi chạy `CafeServer` + `QuanLyCafe_Nhom8`, tự chụp **đủ 5 ảnh thật** (độ phân giải rõ nét, không che mật khẩu/AppPassword/thông tin cá nhân nhạy cảm):

| STT | Màn hình | Tên file gợi ý | Trạng thái dữ liệu nên chuẩn bị trước khi chụp |
| :--- | :--- | :--- | :--- |
| 1 | **FrmAuth** (Đăng nhập 3D GDI+, quên mật khẩu / OTP / quản lý TK) | `01_FrmAuth.png` | Màn hình đăng nhập COFFEE FEFA sắc nét (không để lộ mật khẩu thật). |
| 2 | **FrmMainPOS** (Sơ đồ bàn 4 kênh, gọi món 2 bước, VietQR) | `02_FrmMainPOS.png` | Tab **Tại quán** có ít nhất 2–3 bàn màu cam (đang có đơn) và các bàn xanh (trống); đang chọn 1 bàn có cả món `Chờ xác nhận` và món `Chờ pha chế`, khung phải đã bấm **Tạo mã VietQR**. |
| 3 | **FrmKDS** (Quầy Pha Chế realtime TCP) | `03_FrmKDS.png` | Hàng đợi có 2–4 món chờ pha từ nhiều bàn/kênh (`Bàn 01`, `GrabFood 01`, ...), dòng trạng thái màu xanh `TCP/TLS 1.2 (...)` ở header. |
| 4 | **FrmMenuManager** (Quản lý thực đơn & danh mục) | `04_FrmMenuManager.png` | Lưới danh sách món hiển thị đủ danh mục, giá VNĐ và cả trạng thái đang bán / tạm ẩn. |
| 5 | **FrmStatistics & Chat nội bộ** | `05_FrmStatistics_Chat.png` | Mở song song `FrmStatistics` (có biểu đồ cột doanh thu từ hóa đơn đã thanh toán + tab AuditLogs) và cửa sổ `Chat nội bộ` có vài dòng thông báo tự động từ POS/KDS/Thanh toán. |

## Lưu ý bảo vệ Slide 2–3
- Chụp trực tiếp bằng `Win + Shift + S` trên độ phân giải `1366×768` trở lên (vì `FrmMainPOS` có kích thước gốc `1350×805`).
- Nhớ che hoặc dùng tài khoản demo nếu chụp form có thông tin email thật.
