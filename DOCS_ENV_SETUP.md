# Hướng dẫn Cấu hình Biến môi trường & TLS/SSL (Task 39 — COFFEE FEFA)

> **CẢNH BÁO BẢO MẬT**: Tuyệt đối không commit Gmail App Password, mật khẩu file `.pfx`, hoặc mật khẩu SQL Server lên Git. Thư mục `certs/`, `dist/`, và file `.env` / `*.env` / `*.pfx` đã được thêm vào `.gitignore`.

## 1. Biến môi trường cho `CafeServer`

| Biến môi trường | Bắt buộc | Mô tả | Ví dụ |
| :--- | :--- | :--- | :--- |
| `CAFE_SMTP_EMAIL` | Khi gửi OTP | Địa chỉ Gmail dùng gửi mã OTP 6 số (cổng 587 STARTTLS) | `your-app-sender@gmail.com` |
| `CAFE_SMTP_APP_PASSWORD` | Khi gửi OTP | Mật khẩu ứng dụng Google (16 ký tự, **tạo mới sau khi thu hồi mã cũ**) | `xxxx xxxx xxxx xxxx` |
| `CAFE_TLS_ENABLED` | Khuyến nghị | `true`/`1` để bật TLS 1.2 trên TCP `9000`; `false`/`0` để tắt (chỉ dùng debug/so sánh Wireshark) | `true` |
| `CAFE_TLS_CERT_PATH` | Khi bật TLS | Đường dẫn tới file chứng chỉ `.pfx` nằm **ngoài Git** | `C:\CafeSecrets\cafeserver.pfx` |
| `CAFE_TLS_CERT_PASSWORD` | Khi bật TLS | Mật khẩu bảo vệ file `.pfx` | `<mat-khau-pfx-cua-ban>` |

> Ngoài ra, chuỗi kết nối SQL Server vẫn cấu hình qua `appSettings["CafeDbConnection"]` trong `CafeServer.exe.config` (mặc định Windows Auth cục bộ `Data Source=.;Initial Catalog=CAFE;Integrated Security=True;TrustServerCertificate=True`).

## 2. Tạo chứng chỉ Self-Signed `.pfx` (ngoài Git) cho LAN / Azure VM

Chạy trên **PowerShell** ở máy chạy `CafeServer` (đổi `-DnsName` thành IP/tên miền thật, ví dụ `20.6.131.22` cho Azure VM):

```powershell
New-Item -ItemType Directory -Force -Path "C:\CafeSecrets" | Out-Null

$cert = New-SelfSignedCertificate `
    -Subject "CN=CafeServer-Nhom8" `
    -DnsName "localhost", "127.0.0.1", "20.6.131.22" `
    -KeyAlgorithm RSA -KeyLength 2048 `
    -HashAlgorithm SHA256 `
    -KeyUsage DigitalSignature, KeyEncipherment `
    -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.1") `
    -NotAfter (Get-Date).AddYears(1) `
    -CertStoreLocation "Cert:\CurrentUser\My"

$pwd = ConvertTo-SecureString "<DAT_MAT_KHAU_PFX_MANH>" -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath "C:\CafeSecrets\cafeserver.pfx" -Password $pwd

# In Thumbprint để ghim vào App.config của Client (TlsCertThumbprint)
Write-Host "Thumbprint: $($cert.Thumbprint)"
```

## 3. Set biến môi trường trước khi chạy `CafeServer.exe`

```powershell
# Tạm thời cho phiên PowerShell hiện tại
$env:CAFE_SMTP_EMAIL = "your-app-sender@gmail.com"
$env:CAFE_SMTP_APP_PASSWORD = "xxxx xxxx xxxx xxxx"
$env:CAFE_TLS_ENABLED = "true"
$env:CAFE_TLS_CERT_PATH = "C:\CafeSecrets\cafeserver.pfx"
$env:CAFE_TLS_CERT_PASSWORD = "<DAT_MAT_KHAU_PFX_MANH>"

.\CafeServer\bin\Release\CafeServer.exe
```

Để lưu vĩnh viễn trên Windows Server 2022 (Azure VM), dùng `setx <TEN_BIEN> "<GIA_TRI>" /M` rồi mở lại cửa sổ terminal trước khi chạy `CafeServer.exe`.

Khi cần tắt tạm TLS để bắt gói plaintext so sánh trên Wireshark:

```powershell
$env:CAFE_TLS_ENABLED = "false"
.\CafeServer\bin\Debug\CafeServer.exe
```

## 4. Cấu hình Client (`QuanLyCafe_Nhom8.exe.config`)

- Xem 2 file mẫu đã tạo sẵn:
  - `QuanLyCafe_Nhom8/App.config.azure.example` (Azure VM `20.6.131.22:9000`, `UseTls=true`)
  - `QuanLyCafe_Nhom8/App.config.lan.example` (để trống `ServerIp` để tự dò UDP `9001`, `UseTls=true`)
- Nếu dùng chứng chỉ self-signed, đặt `AllowSelfSignedCert="true"` và điền `TlsCertThumbprint="<THUMBPRINT_IN_O_BUOC_2>"` để ghim đúng chứng chỉ máy chủ.
- Khi Server chạy chế độ `CAFE_TLS_ENABLED=false`, đặt `UseTls="false"` ở Client.

## 5. Việc cần làm thủ công trên tài khoản ngoài repo

1. **Google Account → Security → App Passwords**: thu hồi App Password cũ đã từng nằm trong lịch sử Git, tạo App Password mới rồi set vào `CAFE_SMTP_APP_PASSWORD`.
2. **Telegram `@BotFather`** *(nếu bot cũ trước đây từng hoạt động)*: dùng `/revoke` thu hồi token cũ đã từng có trong `TongHopCode.txt`.
3. Lưu ý `git log` cũ vẫn còn lưu chuỗi đã từng commit trước khi sửa; nếu repo GitHub ở chế độ public, nên xoay (revoke) ngay tất cả key cũ và cân nhắc làm sạch lịch sử Git (`git filter-repo`) nếu giảng viên/nhóm yêu cầu.
