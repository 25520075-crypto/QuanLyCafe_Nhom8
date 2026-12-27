-- =========================================================================
-- KHỞI TẠO CƠ SỞ DỮ LIỆU QUẢN LÝ QUÁN CAFE (CHUẨN 3NF - 7 BẢNG)
-- Đồ án NT106 - Nhóm 8 (An toàn khi chạy lại nhiều lần)
-- =========================================================================

IF DB_ID('CAFE') IS NULL
    CREATE DATABASE CAFE;
GO

USE CAFE;
GO

-- 1. Bảng Users: Lưu tài khoản đăng nhập, mật khẩu mã hóa SHA-256, phân quyền (Admin / Staff) và Gmail OTP
IF OBJECT_ID('dbo.Users', 'U') IS NULL
BEGIN
    CREATE TABLE Users (
        UserId INT IDENTITY(1,1) PRIMARY KEY,
        Username VARCHAR(50) NOT NULL UNIQUE,
        PasswordHash VARCHAR(128) NOT NULL,
        FullName NVARCHAR(100) NOT NULL,
        Role VARCHAR(20) NOT NULL DEFAULT 'Staff',
        Email VARCHAR(100) NULL,
        IsActive BIT NOT NULL DEFAULT 1
    );
END
ELSE IF COL_LENGTH('dbo.Users', 'Email') IS NULL
BEGIN
    ALTER TABLE dbo.Users ADD Email VARCHAR(100) NULL;
END
GO

-- 2. Bảng Categories: Lưu danh mục nhóm đồ uống (Xóa mềm bằng cờ IsActive)
IF OBJECT_ID('dbo.Categories', 'U') IS NULL
BEGIN
    CREATE TABLE Categories (
        CategoryId INT IDENTITY(1,1) PRIMARY KEY,
        CategoryName NVARCHAR(100) NOT NULL,
        IsActive BIT NOT NULL DEFAULT 1
    );
END
GO

-- 3. Bảng Products: Lưu thông tin món nước, giá bán và đường dẫn ảnh
IF OBJECT_ID('dbo.Products', 'U') IS NULL
BEGIN
    CREATE TABLE Products (
        ProductId INT IDENTITY(1,1) PRIMARY KEY,
        CategoryId INT NOT NULL FOREIGN KEY REFERENCES Categories(CategoryId),
        ProductName NVARCHAR(150) NOT NULL,
        Price DECIMAL(18,0) NOT NULL CHECK (Price >= 0),
        ImagePath NVARCHAR(255) NULL,
        IsActive BIT NOT NULL DEFAULT 1
    );
END
GO

-- 4. Bảng Tables: Lưu sơ đồ bàn tại quán và các kênh đơn (Mang về, ShopeeFood, XanhSM, GrabFood)
IF OBJECT_ID('dbo.Tables', 'U') IS NULL
BEGIN
    CREATE TABLE Tables (
        TableId INT IDENTITY(1,1) PRIMARY KEY,
        TableName NVARCHAR(50) NOT NULL,
        Status NVARCHAR(30) NOT NULL DEFAULT N'Trống'
    );
END
GO

-- 5. Bảng Bills: Lưu hóa đơn tổng của từng bàn/đơn, phương thức thanh toán (PaymentMethod) và mã giao dịch Offline (ClientTxId)
IF OBJECT_ID('dbo.Bills', 'U') IS NULL
BEGIN
    CREATE TABLE Bills (
        BillId INT IDENTITY(1,1) PRIMARY KEY,
        TableId INT NOT NULL FOREIGN KEY REFERENCES Tables(TableId),
        UserId INT NULL FOREIGN KEY REFERENCES Users(UserId),
        CheckInTime DATETIME NOT NULL DEFAULT GETDATE(),
        CheckOutTime DATETIME NULL,
        DiscountPercent INT NOT NULL DEFAULT 0 CHECK (DiscountPercent BETWEEN 0 AND 100),
        TotalAmount DECIMAL(18,0) NOT NULL DEFAULT 0,
        PaymentMethod NVARCHAR(50) NULL DEFAULT N'Tiền mặt',
        Status INT NOT NULL DEFAULT 0, -- 0: Chưa thanh toán, 1: Đã thanh toán
        ClientTxId UNIQUEIDENTIFIER NULL
    );
END
ELSE IF COL_LENGTH('dbo.Bills', 'ClientTxId') IS NULL
BEGIN
    ALTER TABLE dbo.Bills ADD ClientTxId UNIQUEIDENTIFIER NULL;
END
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'UQ_Bills_ClientTxId' AND object_id = OBJECT_ID('dbo.Bills')
)
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UQ_Bills_ClientTxId
    ON dbo.Bills(ClientTxId)
    WHERE ClientTxId IS NOT NULL;
END
GO

-- 6. Bảng BillDetails: Lưu chi tiết từng món khách gọi, ghi chú pha chế (Note) và trạng thái pha chế
IF OBJECT_ID('dbo.BillDetails', 'U') IS NULL
BEGIN
    CREATE TABLE BillDetails (
        BillDetailId INT IDENTITY(1,1) PRIMARY KEY,
        BillId INT NOT NULL FOREIGN KEY REFERENCES Bills(BillId),
        ProductId INT NOT NULL FOREIGN KEY REFERENCES Products(ProductId),
        Quantity INT NOT NULL CHECK (Quantity > 0),
        UnitPrice DECIMAL(18,0) NOT NULL,
        Note NVARCHAR(255) NOT NULL DEFAULT N'',
        KitchenStatus NVARCHAR(30) NOT NULL DEFAULT N'Chờ xác nhận'
    );
END
ELSE IF COL_LENGTH('dbo.BillDetails', 'Note') IS NULL
BEGIN
    ALTER TABLE dbo.BillDetails
        ADD Note NVARCHAR(255) NOT NULL
            CONSTRAINT DF_BillDetails_Note DEFAULT N'';
END
GO

-- 7. Bảng AuditLogs: Lưu lịch sử vết hủy món để chống gian lận thu ngân
IF OBJECT_ID('dbo.AuditLogs', 'U') IS NULL
BEGIN
    CREATE TABLE AuditLogs (
        LogId INT IDENTITY(1,1) PRIMARY KEY,
        BillId INT NOT NULL,
        ProductId INT NOT NULL,
        DeletedQuantity INT NOT NULL,
        ActionType NVARCHAR(50) NOT NULL,
        LogTime DATETIME NOT NULL DEFAULT GETDATE()
    );
END
GO

-- TRIGGER TỰ ĐỘNG GHI LỊCH SỬ VÀO BẢNG AuditLogs KHI CÓ THAO TÁC HỦY MÓN TRONG BillDetails
IF OBJECT_ID('dbo.trg_AuditBillDetailDelete', 'TR') IS NOT NULL
    DROP TRIGGER dbo.trg_AuditBillDetailDelete;
GO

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
GO

-- NẠP DỮ LIỆU MẪU (chỉ chèn khi chưa tồn tại)
-- Tài khoản mẫu: admin / admin123 | thungan1 / 123456
IF NOT EXISTS (SELECT 1 FROM Users WHERE Username = 'admin')
    INSERT INTO Users (Username, PasswordHash, FullName, Role)
    VALUES ('admin', '240be518fabd2724ddb6f04eeb1da5967448d7e831c08c8fa822809f74c720a9', N'Duy Anh (Quản lý)', 'Admin');

IF NOT EXISTS (SELECT 1 FROM Users WHERE Username = 'thungan1')
    INSERT INTO Users (Username, PasswordHash, FullName, Role)
    VALUES ('thungan1', '8d969eef6ecad3c29a3a629280e686cf0c3f5d5a86aff3ca12020c923adc6c92', N'Nhân viên Thu ngân', 'Staff');

INSERT INTO Categories (CategoryName)
SELECT v.CategoryName
FROM (VALUES
    (N'Cà phê truyền thống'),
    (N'Trà trái cây'),
    (N'Đá xay & Matcha')
) AS v(CategoryName)
WHERE NOT EXISTS (SELECT 1 FROM Categories c WHERE c.CategoryName = v.CategoryName);

INSERT INTO Products (CategoryId, ProductName, Price, ImagePath)
SELECT c.CategoryId, v.ProductName, v.Price, v.ImagePath
FROM (VALUES
    (N'Cà phê truyền thống', N'Cà phê Đen Đá',  25000, 'Assets/Images/cf_den.png'),
    (N'Cà phê truyền thống', N'Cà phê Sữa Đá',  29000, 'Assets/Images/cf_sua.png'),
    (N'Cà phê truyền thống', N'Bạc Xỉu',        32000, 'Assets/Images/bac_xiu.png'),
    (N'Trà trái cây',        N'Trà Đào Cam Sả', 39000, 'Assets/Images/tra_dao.png'),
    (N'Đá xay & Matcha',     N'Matcha Đá Xay',  45000, 'Assets/Images/matcha.png')
) AS v(CategoryName, ProductName, Price, ImagePath)
JOIN Categories c ON c.CategoryName = v.CategoryName
WHERE NOT EXISTS (SELECT 1 FROM Products p WHERE p.ProductName = v.ProductName);

-- Danh sách bàn phục vụ tại quán + Mua mang về + ShopeeFood/XanhSM + GrabFood
INSERT INTO Tables (TableName, Status)
SELECT v.TableName, N'Trống'
FROM (VALUES
    (N'Bàn 01'), (N'Bàn 02'), (N'Bàn 03'), (N'Bàn 04'),
    (N'Bàn 05'), (N'Bàn 06'), (N'Bàn 07'), (N'Bàn 08'),
    (N'Mang về 01'), (N'Mang về 02'), (N'Mang về 03'), (N'Mang về 04'),
    (N'ShopeeFood 01'), (N'ShopeeFood 02'), (N'ShopeeFood 03'),
    (N'XanhSM 01'), (N'XanhSM 02'), (N'XanhSM 03'),
    (N'GrabFood 01'), (N'GrabFood 02'), (N'GrabFood 03'), (N'GrabFood 04')
) AS v(TableName)
WHERE NOT EXISTS (SELECT 1 FROM Tables t WHERE t.TableName = v.TableName);
GO
