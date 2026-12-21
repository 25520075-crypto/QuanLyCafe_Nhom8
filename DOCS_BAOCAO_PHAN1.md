# BÁO CÁO ĐỒ ÁN PHẦN 1 — COFFEE FEFA (NHÓM 8, NT106)

> *Bản nháp Task 47 — Duy Anh. Toàn bộ cấu trúc bảng, tên cột, trigger, MsgType và luồng xử lý đều bám sát mã nguồn thực tế trong repo (`DATABASE.sql`, `Protocol/Models.cs`, `Protocol/PacketProtocol.cs`, `CafeServer/Program.cs`, `CafeServer/DAL/UserDAL.cs`, `CafeServer/Services/SmartPaymentService.cs`, `QuanLyCafe_Nhom8/GUI/FrmMainPOS.cs`, `FrmMainPOS.Layout.cs`, `FrmKDS.cs`). Các vị trí có nhãn `[CHÈN ẢNH/SỐ LIỆU]` cần bổ sung ảnh thật và số đo thực nghiệm khi hoàn tất Task 42, 43, 46.*

---

## Chương 1. Tổng quan đề tài & Bài toán nghiệp vụ

### 1.1. Đặt vấn đề
Tại các quán cà phê vận hành đồng thời khách ngồi tại quán, khách mua mang về và các đơn giao hàng (ShopeeFood, XanhSM, GrabFood), việc ghi order bằng giấy hoặc lưu dữ liệu cục bộ trên từng máy gây ra 3 vấn đề chính:
- **Độ trễ & sai sót giữa Thu ngân và Quầy Pha Chế**: món khách vừa gọi không tự xuất hiện tại quầy bar, khó đồng bộ khi hủy/sửa món.
- **Khó kiểm soát gian lận nội bộ**: thu ngân có thể tự ý xóa món đã pha chế hoặc giảm giá nếu không có cơ chế duyệt quyền Quản lý và lưu vết xóa món tự động.
- **Hạn chế khi triển khai nhiều máy trạm**: nếu mỗi máy client kết nối trực tiếp tới SQL Server sẽ phải mở cổng CSDL nhạy cảm, lộ thông tin kết nối và khó đồng bộ trạng thái tức thời giữa các máy.

### 1.2. Mục tiêu đề tài COFFEE FEFA
Nhóm 8 xây dựng hệ thống quản lý quán cà phê **COFFEE FEFA** theo mô hình phân tán **Client–Server** bằng `.NET Framework 4.8` (WinForms + Console Server + SQL Server), phục vụ song song hai môi trường:
- **Mạng LAN nội bộ**: máy trạm tự động dò tìm `CafeServer` qua **UDP Broadcast cổng `9001`** (`DISCOVER_COFFEE_FEFA_SERVER`), sau đó thiết lập kết nối **TCP cổng `9000`**.
- **Mạng Internet (Cloud Azure VM)**: máy trạm cấu hình IP tĩnh trong `App.config` (`20.6.131.22:9000`) và kết nối trực tiếp tới `CafeServer` trên Azure VM (Windows Server 2022 + SQL Server 2022).
- **Bảo mật kênh truyền & thông tin xác thực**: đóng gói bản tin bằng khung **4-Byte Length-Prefix Framing** (≤ 1 MB, JSON UTF-8), mã hóa đường truyền TCP `9000` bằng **TLS 1.2 (`SslStream`)**, và tách thông tin Gmail SMTP / mật khẩu chứng chỉ `.pfx` ra biến môi trường ngoài Git.

### 1.3. Định hướng Thin Client & Thay thế Telegram Bot bằng Chat TCP nội bộ
- **Thin Client**: chỉ `CafeServer` giữ kết nối trực tiếp tới SQL Server; máy trạm giao tiếp thông qua gói tin `PacketMessage` (TCP `9000`). Trong nhánh hiện tại, `FrmMainPOS` và `FrmKDS` đã chuyển hoàn toàn sang `NetworkClient`, còn các màn hình phụ (`FrmAuth`, `FrmMenuManager`, `FrmStatistics`) đang trong lộ trình hoàn tất chuyển đổi qua `MenuProxyService` / `UserProxyService` / `STATS_REVENUE_REQ` (Task 38, Task 40).
- **Chat TCP nội bộ (`CHAT_MESSAGE`)**: thay vì phụ thuộc dịch vụ bên ngoài như Telegram Bot (phát sinh độ trễ polling và rủi ro lộ Bot Token), nhóm chuyển sang **kênh Chat LAN/Cloud Broadcast ngay trên cùng kết nối TCP `9000`**. Kênh này vừa cho phép nhân viên nhắn tin điều phối tức thời, vừa tự động phát thông báo khi gửi pha chế, làm xong món, cảnh báo hủy món đã gửi bếp và thanh toán thành công.

### 1.4. Phân quyền vai trò (RBAC)
Hệ thống chia 2 vai trò chính trong bảng `Users.Role` (`Admin` / `Staff`) và kiểm tra quyền phía máy chủ (`session.IsAdmin`, trả về `PERMISSION_DENIED` khi không đủ quyền):

| Vai trò | Quyền nghiệp vụ chính |
| :--- | :--- |
| **Admin (Quản lý)** | Toàn bộ quyền của `Staff`; quản lý tài khoản nhân viên (`GET_USERS_REQ`, `ADMIN_SEND_CREATE_OTP_REQ`, `ADMIN_CREATE_USER_REQ`, `TOGGLE_USER_REQ`, `DELETE_USER_REQ`); quản lý thực đơn & danh mục (`ADD_CATEGORY_REQ`, `INSERT/UPDATE/TOGGLE/DELETE_PRODUCT_REQ`); xem thống kê doanh thu (`STATS_REVENUE_REQ`); duyệt hủy món đã gửi pha chế & duyệt giảm giá (`VERIFY_MANAGER_REQ`). |
| **Staff (Thu ngân / Pha chế)** | Đăng nhập, thao tác bán hàng 4 kênh trên POS (gọi món, gửi pha chế, chuyển/gộp bàn, tạo mã VietQR, in bill, thanh toán), nhận/hoàn tất đơn trên màn hình KDS và trao đổi qua Chat TCP nội bộ. Không thể tự xóa món đã gửi bếp hoặc áp giảm giá nếu không có tài khoản Admin phê duyệt. |

`[CHÈN ẢNH/SỐ LIỆU: Sơ đồ kiến trúc tổng quan 3 project Protocol / CafeServer / QuanLyCafe_Nhom8]`

---

## Chương 2. Phân tích nghiệp vụ bán hàng, KDS & Thanh toán VietQR

### 2.1. Mô hình bán hàng 4 kênh & Sơ đồ bàn (`FrmMainPOS`)
Tất cả bàn và mã đơn của các kênh bán hàng được thống nhất trong bảng `Tables` và phân loại theo tiền tố `TableName` trong `FrmMainPOS.GetChannel(...)`:

| Kênh bán hàng | Tab giao diện | Tiền tố `TableName` | Số lượng mẫu trong `DATABASE.sql` | Phương thức thanh toán mặc định |
| :--- | :--- | :--- | :---: | :--- |
| Tại quán (`DineIn`) | `Tại quán` | `Bàn 01` – `Bàn 08` | 8 | `Tiền mặt` |
| Mang về (`TakeAway`) | `Mang về` | `Mang về 01` – `Mang về 04` | 4 | `Tiền mặt` |
| Đối tác giao hàng 1 (`ShopeeXanh`) | `Shopee & XanhSM` | `ShopeeFood 01–03`, `XanhSM 01–03` | 6 | `ShopeeFood / XanhSM` |
| Đối tác giao hàng 2 (`Grab`) | `GrabFood` | `GrabFood 01` – `GrabFood 04` | 4 | `GrabFood` |
| **Tổng cộng** | **4 tab** | | **22 bàn/đơn** | |

Trên sơ đồ bàn, nút bàn đổi màu trực quan: **Xanh lá** (`Trống`) và **Cam** (đang có hóa đơn chưa thanh toán), giúp thu ngân theo dõi nhanh toàn bộ đơn đang mở.

### 2.2. Quy trình gọi món 2 bước & Kiểm soát hủy món / giảm giá
Để tránh gửi nhầm món xuống quầy pha chế, mỗi dòng món (`BillDetails.KitchenStatus`) đi qua quy trình 2 bước:
1. **Bước 1 — Ghi nháp tại bàn (`ADD_ITEM_REQ`)**: khi thu ngân chọn món + số lượng và bấm `+ Thêm món`, dòng món được thêm với trạng thái mặc định `Chờ xác nhận` (nháp, chưa gửi bar). Server bọc thao tác bằng khóa `_tableLocks` theo `TableId` (timeout `500ms`, trả `TABLE_BUSY` nếu bàn đang bị máy khác thao tác), sau đó broadcast `TABLE_STATUS_CHANGED`.
2. **Bước 2 — Gửi xuống quầy pha chế (`SEND_KITCHEN_REQ`)**: sau khi kiểm tra lại với khách, thu ngân bấm `GỬI PHA CHẾ`. Server chuyển các món nháp sang trạng thái chờ pha, trả về `SentCount`, broadcast `KDS_NEW_ORDER` và Client tự phát thêm thông báo qua `CHAT_MESSAGE`.
3. **Quy tắc hủy món (`REMOVE_ITEM_REQ`)**:
   - Nếu món **chưa gửi pha chế** (`nháp` / `chưa gửi` / `mới gọi` / `chờ xác nhận`), thu ngân được phép hủy trực tiếp.
   - Nếu món **đã gửi pha chế** (`chờ pha` / `đang pha` / `hoàn thành` / `đã phục vụ`...), hệ thống bắt buộc mở hộp thoại **Yêu cầu Quản lý phê duyệt** (`VERIFY_MANAGER_REQ`), đồng thời phát cảnh báo hủy món lên `CHAT_MESSAGE` kèm tên món, bàn và tên Quản lý duyệt.
4. **Duyệt giảm giá**: áp dụng mức giảm `> 0%` (tối đa `100%`) cũng yêu cầu xác thực tài khoản Quản lý qua `VERIFY_MANAGER_REQ`.

### 2.3. Chuyển bàn & Gộp bàn chống Deadlock
- **Chuyển bàn (`MOVE_TABLE_REQ`)**: hộp thoại trực quan chỉ cho phép chọn bàn đích đang **Trống**, chuyển toàn bộ hóa đơn sang bàn đích (đồng thời chuyển mức giảm giá đã duyệt ở phía Client nếu có).
- **Gộp bàn (`MERGE_TABLE_REQ`)**: hộp thoại trực quan chỉ cho phép chọn bàn đích đang **Có khách**, gộp chung chi tiết hóa đơn vào bàn đích và reset mức giảm giá về `0%` để tránh áp nhầm khuyến mãi.
- Cả hai thao tác trên `CafeServer` đều dùng `ExecuteWithDualTableLock(Math.Min(srcId, dstId), Math.Max(srcId, dstId), ...)` để phá vỡ điều kiện chờ vòng (Circular Wait), ngăn Deadlock khi 2 máy POS thao tác chéo nhau.

### 2.4. Luồng KDS Realtime 2 chiều (`FrmKDS`)
Thay thế cơ chế `Timer` polling 3 giây trước đây, màn hình quầy pha chế sử dụng sự kiện TCP Server Push:

```mermaid
sequenceDiagram
    participant POS as Máy Thu ngân (FrmMainPOS)
    participant SRV as CafeServer (TCP 9000)
    participant DB as SQL Server (CAFE)
    participant KDS as Quầy Pha Chế (FrmKDS)

    POS->>SRV: SEND_KITCHEN_REQ (TableId)
    SRV->>DB: Cập nhật trạng thái món -> Chờ pha chế
    SRV-->>POS: OK (SentCount)
    SRV-->>KDS: Broadcast KDS_NEW_ORDER
    KDS->>SRV: GET_PENDING_KDS_REQ
    SRV-->>KDS: Danh sách món cần pha (KitchenItemDTO)
    Note over KDS: Phát âm thanh Asterisk báo có đơn mới

    KDS->>SRV: KDS_COMPLETE_ITEM_REQ (BillDetailId)
    SRV->>DB: Đánh dấu hoàn thành món
    SRV-->>KDS: OK (Done = true)
    SRV-->>POS: Broadcast KDS_ITEM_DONE
    Note over POS: Tự động làm mới hóa đơn & sơ đồ bàn
```

- Khi `FrmKDS` reconnect sau rớt mạng, sự kiện `OnConnectionStateChanged(true, ...)` tự gọi đồng bộ lại danh sách món đang chờ (`GET_PENDING_KDS_REQ`).
- Khi thoát app hoặc rớt mạng, `NetworkClient` sử dụng `BeginInvoke` để cập nhật UI WinForms an toàn luồng và `ConfigureAwait(false)` trong tầng mạng để tránh UI Deadlock.

`[CHÈN ẢNH/SỐ LIỆU: Ảnh chụp FrmMainPOS và FrmKDS + số đo độ trễ đẩy KDS thực tế (ms)]`

### 2.5. Thanh toán VietQR API v2 (3 tầng dự phòng) & Xuất hóa đơn PDF
Khi thu ngân bấm `Tạo mã VietQR`, Client ưu tiên gửi `GET_VIETQR_REQ` lên `CafeServer` (trả về ảnh PNG dạng Base64 trong `QrResponseDTO`); nếu kết nối Server gặp sự cố, Client có thể dự phòng gọi trực tiếp `SmartPaymentService.GetQrBitmap(...)`. Trong `SmartPaymentService`, ảnh QR được tạo theo cơ chế **3 tầng dự phòng**:

1. **Tầng 1 — API VietQR chính thức (`img.vietqr.io`)**: tải mẫu `compact2.png` kèm mã ngân hàng Vietcombank (`970436`), số tài khoản, số tiền làm tròn và nội dung `Thanh toan <TenBan>`. Dữ liệu trả về được kiểm tra bằng `Image.FromStream(...)` để tránh lưu nhầm trang HTML lỗi (Cloudflare/proxy).
2. **Tầng 2 — Tự sinh payload EMVCo Napas247 + CRC-16/CCITT**: khi tầng 1 lỗi, hệ thống tự lắp chuỗi EMVCo theo chuẩn VietQR/Napas247 (tag `00`, `01`, `38` chứa GUID `A000000727` + `QRIBFTTA`, tag `53=704` VNĐ, tag `54` số tiền, tag `58=VN`, tag `62` nội dung không dấu tối đa 25 ký tự, tag `63` checksum **CRC-16/CCITT** đa thức `0x1021`, giá trị khởi tạo `0xFFFF`), sau đó gọi `api.qrserver.com/v1/create-qr-code/` và vẽ thành thẻ Vietcombank.
3. **Tầng 3 — Dự phòng Offline**: tìm file ảnh QR tĩnh lưu cạnh file thực thi (`vietqr.png`, `vietqr.jpg`, `qr_vcb.png`, ...); nếu không có sẽ vẽ khung thẻ kèm ma trận QR mô phỏng `21×21` (seed cố định) để giao diện và phiếu tạm tính không bao giờ vỡ/hiển thị dấu `X` đỏ.

Sau khi xem trước phiếu tính tiền (`BuildReceiptText` + `ShowReceiptPreviewDialog`), thu ngân có thể xuất ra máy in hoặc **Microsoft Print to PDF** thông qua `PrintDocument` / `PrintDialog` (chèn kèm ảnh mã VietQR ở dưới hóa đơn). Khi bấm `XÁC NHẬN THANH TOÁN`, `CHECKOUT_REQ` được thực thi dưới `_tableLocks` để chốt hóa đơn (`Status = 1`), giải phóng bàn về `Trống`, broadcast `TABLE_STATUS_CHANGED` và phát thông báo `[THANH TOÁN]` lên `CHAT_MESSAGE`.

---

## Chương 3. Thiết kế Cơ sở dữ liệu `CAFE` (Chuẩn 3NF — 7 bảng & Trigger)

### 3.1. Sơ đồ ERD (theo đúng `DATABASE.sql`)

```mermaid
erDiagram
    Users ||--o{ Bills : "lập hóa đơn (UserId, nullable)"
    Categories ||--o{ Products : "phân loại (CategoryId)"
    Tables ||--o{ Bills : "gắn bàn / kênh (TableId)"
    Bills ||--o{ BillDetails : "gồm chi tiết (BillId)"
    Products ||--o{ BillDetails : "được gọi (ProductId)"

    Users {
        int UserId PK "IDENTITY(1,1)"
        varchar_50 Username UK "NOT NULL"
        varchar_128 PasswordHash "NOT NULL (SHA-256)"
        nvarchar_100 FullName "NOT NULL"
        varchar_20 Role "NOT NULL DEFAULT 'Staff'"
        bit IsActive "NOT NULL DEFAULT 1"
        varchar_100 Email "NULL (bổ sung tự động bởi UserDAL)"
    }

    Categories {
        int CategoryId PK "IDENTITY(1,1)"
        nvarchar_100 CategoryName "NOT NULL"
        bit IsActive "NOT NULL DEFAULT 1"
    }

    Products {
        int ProductId PK "IDENTITY(1,1)"
        int CategoryId FK "NOT NULL"
        nvarchar_150 ProductName "NOT NULL"
        decimal_18_0 Price "NOT NULL CHECK >= 0"
        nvarchar_255 ImagePath "NULL"
        bit IsActive "NOT NULL DEFAULT 1"
    }

    Tables {
        int TableId PK "IDENTITY(1,1)"
        nvarchar_50 TableName "NOT NULL"
        nvarchar_30 Status "NOT NULL DEFAULT N'Trống'"
    }

    Bills {
        int BillId PK "IDENTITY(1,1)"
        int TableId FK "NOT NULL"
        int UserId FK "NULL"
        datetime CheckInTime "NOT NULL DEFAULT GETDATE()"
        datetime CheckOutTime "NULL"
        int DiscountPercent "NOT NULL CHECK 0..100"
        decimal_18_0 TotalAmount "NOT NULL DEFAULT 0"
        nvarchar_50 PaymentMethod "NULL DEFAULT N'Tiền mặt'"
        int Status "0: Chưa TT, 1: Đã TT"
    }

    BillDetails {
        int BillDetailId PK "IDENTITY(1,1)"
        int BillId FK "NOT NULL"
        int ProductId FK "NOT NULL"
        int Quantity "NOT NULL CHECK > 0"
        decimal_18_0 UnitPrice "NOT NULL"
        nvarchar_30 KitchenStatus "DEFAULT N'Chờ xác nhận'"
    }

    AuditLogs {
        int LogId PK "IDENTITY(1,1)"
        int BillId "NOT NULL (không FK để giữ log)"
        int ProductId "NOT NULL (không FK để giữ log)"
        int DeletedQuantity "NOT NULL"
        nvarchar_50 ActionType "NOT NULL"
        datetime LogTime "NOT NULL DEFAULT GETDATE()"
    }
```

> **Ghi chú đồng bộ schema thực tế**: Script gốc `DATABASE.sql` tạo 7 bảng chuẩn 3NF không có cột `Users.Email`; khi `CafeServer` khởi chạy, `UserDAL.EnsureUsersSchemaAndDefaultAdmin()` tự động kiểm tra và `ALTER TABLE dbo.Users ADD Email VARCHAR(100) NULL` để hỗ trợ chức năng quên mật khẩu và tạo tài khoản bằng OTP Gmail. Ngoài ra, file bản sao cũ `QuanLyCafe_Nhom8/Database/script.sql` dòng 107 còn một ký tự thừa `u` cuối dòng — cần dùng file chuẩn `DATABASE.sql` ở thư mục gốc khi triển khai.

### 3.2. Từ điển dữ liệu 7 bảng

#### Bảng 1: `Users` — Tài khoản & phân quyền
| Cột | Kiểu dữ liệu | Ràng buộc / Mặc định | Ý nghĩa |
| :--- | :--- | :--- | :--- |
| `UserId` | `INT` | `PK, IDENTITY(1,1)` | Mã định danh nội bộ tài khoản |
| `Username` | `VARCHAR(50)` | `NOT NULL, UNIQUE` | Tên đăng nhập |
| `PasswordHash` | `VARCHAR(128)` | `NOT NULL` | Chuỗi băm SHA-256 (hex 64 ký tự) |
| `FullName` | `NVARCHAR(100)` | `NOT NULL` | Họ tên hiển thị |
| `Role` | `VARCHAR(20)` | `NOT NULL, DEFAULT 'Staff'` | Vai trò (`Admin` / `Staff`) |
| `IsActive` | `BIT` | `NOT NULL, DEFAULT 1` | `1`: hoạt động, `0`: đã khóa |
| `Email` | `VARCHAR(100)` | `NULL` *(tự thêm bởi `UserDAL`)* | Gmail liên kết nhận OTP 6 số |

#### Bảng 2: `Categories` — Danh mục đồ uống
| Cột | Kiểu dữ liệu | Ràng buộc / Mặc định | Ý nghĩa |
| :--- | :--- | :--- | :--- |
| `CategoryId` | `INT` | `PK, IDENTITY(1,1)` | Mã danh mục |
| `CategoryName` | `NVARCHAR(100)` | `NOT NULL` | Tên danh mục |
| `IsActive` | `BIT` | `NOT NULL, DEFAULT 1` | Cờ xóa mềm danh mục |

#### Bảng 3: `Products` — Thực đơn đồ uống
| Cột | Kiểu dữ liệu | Ràng buộc / Mặc định | Ý nghĩa |
| :--- | :--- | :--- | :--- |
| `ProductId` | `INT` | `PK, IDENTITY(1,1)` | Mã món |
| `CategoryId` | `INT` | `NOT NULL, FK → Categories` | Danh mục của món |
| `ProductName` | `NVARCHAR(150)` | `NOT NULL` | Tên món nước |
| `Price` | `DECIMAL(18,0)` | `NOT NULL, CHECK (Price >= 0)` | Giá bán niêm yết (VNĐ) |
| `ImagePath` | `NVARCHAR(255)` | `NULL` | Đường dẫn ảnh minh họa |
| `IsActive` | `BIT` | `NOT NULL, DEFAULT 1` | `1`: đang bán, `0`: ngừng bán (ẩn mềm) |

#### Bảng 4: `Tables` — Sơ đồ bàn & Kênh giao hàng
| Cột | Kiểu dữ liệu | Ràng buộc / Mặc định | Ý nghĩa |
| :--- | :--- | :--- | :--- |
| `TableId` | `INT` | `PK, IDENTITY(1,1)` | Mã bàn/kênh |
| `TableName` | `NVARCHAR(50)` | `NOT NULL` | Tên bàn/kênh (`Bàn 01`, `Mang về 01`, `ShopeeFood 01`, `XanhSM 01`, `GrabFood 01`, ...) |
| `Status` | `NVARCHAR(30)` | `NOT NULL, DEFAULT N'Trống'` | Trạng thái bàn (`Trống` / có đơn) |

#### Bảng 5: `Bills` — Hóa đơn tổng
| Cột | Kiểu dữ liệu | Ràng buộc / Mặc định | Ý nghĩa |
| :--- | :--- | :--- | :--- |
| `BillId` | `INT` | `PK, IDENTITY(1,1)` | Mã hóa đơn |
| `TableId` | `INT` | `NOT NULL, FK → Tables` | Bàn / kênh của hóa đơn |
| `UserId` | `INT` | `NULL, FK → Users` | Nhân viên phụ trách |
| `CheckInTime` | `DATETIME` | `NOT NULL, DEFAULT GETDATE()` | Thời điểm mở hóa đơn |
| `CheckOutTime` | `DATETIME` | `NULL` | Thời điểm thanh toán |
| `DiscountPercent` | `INT` | `NOT NULL, DEFAULT 0, CHECK (0..100)` | Tỷ lệ giảm giá (%) do Admin duyệt |
| `TotalAmount` | `DECIMAL(18,0)` | `NOT NULL, DEFAULT 0` | Tổng tiền sau giảm giá (VNĐ) |
| `PaymentMethod` | `NVARCHAR(50)` | `NULL, DEFAULT N'Tiền mặt'` | Phương thức (`Tiền mặt`, `Chuyển khoản QR`, `ShopeeFood / XanhSM`, `GrabFood`) |
| `Status` | `INT` | `NOT NULL, DEFAULT 0` | `0`: chưa thanh toán, `1`: đã thanh toán |

#### Bảng 6: `BillDetails` — Chi tiết món gọi
| Cột | Kiểu dữ liệu | Ràng buộc / Mặc định | Ý nghĩa |
| :--- | :--- | :--- | :--- |
| `BillDetailId` | `INT` | `PK, IDENTITY(1,1)` | Mã dòng chi tiết |
| `BillId` | `INT` | `NOT NULL, FK → Bills` | Hóa đơn cha |
| `ProductId` | `INT` | `NOT NULL, FK → Products` | Món nước |
| `Quantity` | `INT` | `NOT NULL, CHECK (Quantity > 0)` | Số lượng gọi |
| `UnitPrice` | `DECIMAL(18,0)` | `NOT NULL` | Đơn giá chốt tại thời điểm gọi (bảo toàn lịch sử dù giá món đổi) |
| `KitchenStatus` | `NVARCHAR(30)` | `NOT NULL, DEFAULT N'Chờ xác nhận'` | Trạng thái pha chế (`Chờ xác nhận` → `Chờ pha chế` → `Đã phục vụ`) |

#### Bảng 7: `AuditLogs` — Nhật ký hủy món chống gian lận
| Cột | Kiểu dữ liệu | Ràng buộc / Mặc định | Ý nghĩa |
| :--- | :--- | :--- | :--- |
| `LogId` | `INT` | `PK, IDENTITY(1,1)` | Mã bản ghi log |
| `BillId` | `INT` | `NOT NULL` | Mã hóa đơn liên quan |
| `ProductId` | `INT` | `NOT NULL` | Mã món bị xóa |
| `DeletedQuantity` | `INT` | `NOT NULL` | Số lượng đã xóa |
| `ActionType` | `NVARCHAR(50)` | `NOT NULL` | Mô tả hành động (`N'Hủy món khỏi hóa đơn'`) |
| `LogTime` | `DATETIME` | `NOT NULL, DEFAULT GETDATE()` | Thời điểm ghi vết tự động |

### 3.3. Dữ liệu mẫu khởi tạo (`DATABASE.sql`)
- **2 tài khoản**: `admin` (`Admin`), `thungan1` (`Staff`).
- **3 danh mục**: `Cà phê truyền thống`, `Trà trái cây`, `Đá xay & Matcha`.
- **5 món mẫu**: `Cà phê Đen Đá` (25.000 đ), `Cà phê Sữa Đá` (29.000 đ), `Bạc Xỉu` (32.000 đ), `Trà Đào Cam Sả` (39.000 đ), `Matcha Đá Xay` (45.000 đ).
- **22 bàn/kênh**: 8 Tại quán + 4 Mang về + 3 ShopeeFood + 3 XanhSM + 4 GrabFood.

### 3.4. Cơ chế bảo toàn dữ liệu lịch sử & Trigger `trg_AuditBillDetailDelete`
1. **Ẩn mềm thực đơn (`Products.IsActive` & `Categories.IsActive`)**: khi Admin yêu cầu xóa món (`DELETE_PRODUCT_REQ`), `CafeServer` kiểm tra `_menuDal.IsProductUsedInBills(prodId)`. Nếu món đã từng xuất hiện trong hóa đơn cũ, Server từ chối xóa cứng (trả mã `PRODUCT_IN_USE`), buộc chuyển sang `Ngừng bán` (`IsActive = 0`). Kết hợp lưu `BillDetails.UnitPrice` riêng biệt giúp báo cáo doanh thu lịch sử luôn chính xác ngay cả khi đổi giá hoặc ngừng bán món.
2. **Trigger tự động ghi vết xóa món (`trg_AuditBillDetailDelete`)**: gắn trực tiếp ở tầng SQL Server để đảm bảo **mọi thao tác `DELETE` trên `BillDetails`** (dù xuất phát từ ứng dụng hay truy vấn trực tiếp) đều bị ghi vết không thể bỏ qua:

```sql
CREATE TRIGGER trg_AuditBillDetailDelete
ON BillDetails
AFTER DELETE
AS
BEGIN
    SET NOCOUNT ON;
    INSERT INTO AuditLogs (BillId, ProductId, DeletedQuantity, ActionType, LogTime)
    SELECT d.BillId, d.ProductId, d.Quantity, N'Hủy món khỏi hóa đơn', GETDATE()
    FROM deleted d;
END;
```

Bảng `AuditLogs` cố ý **không đặt khóa ngoại ràng buộc xóa dây chuyền** với `Bills` / `Products` nhằm giữ lại lịch sử kiểm toán nguyên vẹn.

`[CHÈN ẢNH/SỐ LIỆU: Ảnh chụp Database Diagram từ SSMS và bảng AuditLogs thực tế sau khi hủy món]`
