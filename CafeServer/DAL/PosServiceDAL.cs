using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Security.Cryptography;
using System.Text;
using Protocol;

namespace CafeServer.DAL
{
    public class PosServiceDAL
    {
        // Hàm khởi tạo: Tự động kiểm tra và bổ sung các kênh bán hàng (Mang về, Shopee, XanhSM, Grab) và cột PaymentMethod nếu DB cũ chưa có
        public PosServiceDAL()
        {
            try
            {
                EnsureOrderChannelsAndColumnsSeeded();
            }
            catch
            {
                // Bỏ qua nếu SQL tạm thời chưa sẵn sàng khi khởi tạo
            }
        }

        // Tự động nâng cấp bảng Tables và Bills an toàn mà không cần xóa Database cũ
        public void EnsureOrderChannelsAndColumnsSeeded()
        {
            string sql = @"
                -- Tự động thêm cột PaymentMethod (Phương thức thanh toán) vào bảng Bills nếu chưa có
                IF COL_LENGTH('dbo.Bills', 'PaymentMethod') IS NULL
                BEGIN
                    ALTER TABLE dbo.Bills ADD PaymentMethod NVARCHAR(50) NULL DEFAULT N'Tiền mặt';
                END

                -- Tự động thêm cột ClientTxId (mã giao dịch chống lưu trùng khi đồng bộ Offline) vào bảng Bills nếu chưa có
                IF COL_LENGTH('dbo.Bills', 'ClientTxId') IS NULL
                BEGIN
                    ALTER TABLE dbo.Bills ADD ClientTxId UNIQUEIDENTIFIER NULL;
                END

                IF COL_LENGTH('dbo.BillDetails', 'Note') IS NULL
                BEGIN
                    ALTER TABLE dbo.BillDetails ADD Note NVARCHAR(255) NOT NULL DEFAULT N'';
                END

                -- Tự động thêm các bàn Mua mang về nếu chưa có
                IF NOT EXISTS (SELECT 1 FROM Tables WHERE TableName LIKE N'Mang về%')
                BEGIN
                    INSERT INTO Tables (TableName, Status) VALUES
                    (N'Mang về 01', N'Trống'),
                    (N'Mang về 02', N'Trống'),
                    (N'Mang về 03', N'Trống'),
                    (N'Mang về 04', N'Trống');
                END

                -- Tự động thêm các đơn ShopeeFood và XanhSM nếu chưa có
                IF NOT EXISTS (SELECT 1 FROM Tables WHERE TableName LIKE N'Shopee%' OR TableName LIKE N'XanhSM%')
                BEGIN
                    INSERT INTO Tables (TableName, Status) VALUES
                    (N'ShopeeFood 01', N'Trống'),
                    (N'ShopeeFood 02', N'Trống'),
                    (N'ShopeeFood 03', N'Trống'),
                    (N'XanhSM 01', N'Trống'),
                    (N'XanhSM 02', N'Trống'),
                    (N'XanhSM 03', N'Trống');
                END

                -- Tự động thêm các đơn GrabFood nếu chưa có
                IF NOT EXISTS (SELECT 1 FROM Tables WHERE TableName LIKE N'GrabFood%')
                BEGIN
                    INSERT INTO Tables (TableName, Status) VALUES
                    (N'GrabFood 01', N'Trống'),
                    (N'GrabFood 02', N'Trống'),
                    (N'GrabFood 03', N'Trống'),
                    (N'GrabFood 04', N'Trống');
                END";
            DatabaseHelper.ExecuteNonQuery(sql);

            // Tách riêng batch để SQL Server nhận diện cột ClientTxId vừa thêm trước khi tạo chỉ mục duy nhất lọc
            string indexSql = @"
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
                END";
            DatabaseHelper.ExecuteNonQuery(indexSql);
        }

        // Hàm băm mật khẩu sang chuỗi SHA-256 để kiểm tra quyền Quản lý (Admin)
        public static string ComputeSha256(string rawText)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(rawText));
                StringBuilder sb = new StringBuilder();
                foreach (byte b in bytes)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }

        // Kiểm tra tài khoản Quản lý (Admin) khi thực hiện thao tác nhạy cảm: Hủy món hoặc Giảm giá
        public bool VerifyManagerAccount(string username, string password, out string managerFullName)
        {
            managerFullName = "";
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                return false;

            string hash = ComputeSha256(password);
            string query = @"
                SELECT FullName, Role 
                FROM Users 
                WHERE Username = @User AND PasswordHash = @Hash AND IsActive = 1";
            DataTable dt = DatabaseHelper.ExecuteQuery(query, new SqlParameter[]
            {
                new SqlParameter("@User", username.Trim()),
                new SqlParameter("@Hash", hash)
            });

            if (dt.Rows.Count == 0)
                return false;

            string role = dt.Rows[0]["Role"].ToString();
            managerFullName = dt.Rows[0]["FullName"].ToString();
            return role.Equals("Admin", StringComparison.OrdinalIgnoreCase);
        }

        // Lấy toàn bộ danh sách Bàn / Đơn từ bảng Tables
        public List<TableDTO> GetAllTables()
        {
            List<TableDTO> list = new List<TableDTO>();
            DataTable dt = DatabaseHelper.ExecuteQuery("SELECT TableId, TableName, Status FROM Tables ORDER BY TableId");
            foreach (DataRow row in dt.Rows)
            {
                list.Add(new TableDTO
                {
                    TableId = Convert.ToInt32(row["TableId"]),
                    TableName = row["TableName"].ToString(),
                    Status = row["Status"].ToString()
                });
            }
            return list;
        }

        // Tìm thông tin 1 bàn theo mã TableId
        public TableDTO GetTableById(int tableId)
        {
            DataTable dt = DatabaseHelper.ExecuteQuery("SELECT TableId, TableName, Status FROM Tables WHERE TableId = @Id",
                new SqlParameter[] { new SqlParameter("@Id", tableId) });
            if (dt.Rows.Count == 0) return null;
            return new TableDTO
            {
                TableId = Convert.ToInt32(dt.Rows[0]["TableId"]),
                TableName = dt.Rows[0]["TableName"].ToString(),
                Status = dt.Rows[0]["Status"].ToString()
            };
        }

        // Lấy danh sách các món nước đang mở bán (IsActive = 1)
        public List<ProductDTO> GetActiveProducts()
        {
            List<ProductDTO> list = new List<ProductDTO>();
            DataTable dt = DatabaseHelper.ExecuteQuery("SELECT ProductId, CategoryId, ProductName, Price, ImagePath FROM Products WHERE IsActive = 1");
            foreach (DataRow row in dt.Rows)
            {
                list.Add(new ProductDTO
                {
                    ProductId = Convert.ToInt32(row["ProductId"]),
                    CategoryId = row["CategoryId"] == DBNull.Value ? 0 : Convert.ToInt32(row["CategoryId"]),
                    ProductName = row["ProductName"].ToString(),
                    Price = Convert.ToDecimal(row["Price"]),
                    ImagePath = row["ImagePath"] == DBNull.Value ? "" : row["ImagePath"].ToString()
                });
            }
            return list;
        }

        // Lấy danh sách các món khách đã gọi tại bàn đang chọn (chỉ lấy hóa đơn chưa thanh toán Status = 0)
        public DataTable GetBillDetailsByTable(int tableId)
        {
            string query = @"
                SELECT bd.BillId, bd.BillDetailId, p.ProductName AS [Tên món], bd.Quantity AS [SL], bd.UnitPrice AS [Đơn giá],
                       (bd.Quantity * bd.UnitPrice) AS [Thành tiền], bd.KitchenStatus AS [Trạng thái],
                       ISNULL(bd.Note, N'') AS [Ghi chú]
                FROM BillDetails bd
                INNER JOIN Bills b ON bd.BillId = b.BillId
                INNER JOIN Products p ON bd.ProductId = p.ProductId
                WHERE b.TableId = @TableId AND b.Status = 0";
            return DatabaseHelper.ExecuteQuery(query, new SqlParameter[] { new SqlParameter("@TableId", tableId) });
        }

        // Thêm món vào bàn với trạng thái ban đầu là 'Chờ xác nhận' (Order nháp để đọc lại cho khách trước khi gửi pha chế)
        public void AddItemToTable(int tableId, int productId, int quantity, string note = "")
        {
            note = (note ?? "").Trim();
            if (note.Length > 255) throw new ArgumentException("Ghi chú tối đa 255 ký tự.");

            using (SqlConnection conn = DatabaseHelper.GetConnection())
            {
                conn.Open();
                // Sử dụng SqlTransaction để đảm bảo toàn vẹn dữ liệu khi vừa tạo Bill vừa thêm BillDetails
                using (SqlTransaction trans = conn.BeginTransaction())
                {
                    try
                    {
                        int billId = -1;
                        using (SqlCommand cmdCheckBill = new SqlCommand("SELECT TOP 1 BillId FROM Bills WHERE TableId = @TableId AND Status = 0", conn, trans))
                        {
                            cmdCheckBill.Parameters.AddWithValue("@TableId", tableId);
                            object res = cmdCheckBill.ExecuteScalar();
                            if (res != null && res != DBNull.Value)
                            {
                                billId = Convert.ToInt32(res);
                            }
                        }

                        // Nếu bàn chưa có hóa đơn thì tạo hóa đơn mới và đổi trạng thái bàn sang 'Có khách'
                        if (billId == -1)
                        {
                            using (SqlCommand cmdCreateBill = new SqlCommand("INSERT INTO Bills (TableId, CheckInTime, Status) OUTPUT INSERTED.BillId VALUES (@TableId, GETDATE(), 0)", conn, trans))
                            {
                                cmdCreateBill.Parameters.AddWithValue("@TableId", tableId);
                                billId = Convert.ToInt32(cmdCreateBill.ExecuteScalar());
                            }

                            using (SqlCommand cmdUpdateTable = new SqlCommand("UPDATE Tables SET Status = N'Có khách' WHERE TableId = @TableId", conn, trans))
                            {
                                cmdUpdateTable.Parameters.AddWithValue("@TableId", tableId);
                                cmdUpdateTable.ExecuteNonQuery();
                            }
                        }

                        decimal unitPrice = 0;
                        using (SqlCommand cmdPrice = new SqlCommand("SELECT Price FROM Products WHERE ProductId = @ProductId", conn, trans))
                        {
                            cmdPrice.Parameters.AddWithValue("@ProductId", productId);
                            unitPrice = Convert.ToDecimal(cmdPrice.ExecuteScalar());
                        }

                        // Kiểm tra xem món đó đã có ở trạng thái 'Chờ xác nhận' chưa, nếu có thì cộng dồn số lượng
                        int existingDraftDetailId = -1;
                        using (SqlCommand cmdCheckItem = new SqlCommand(@"
                            SELECT TOP 1 BillDetailId FROM BillDetails
                            WHERE BillId = @BillId AND ProductId = @ProductId AND UnitPrice = @UnitPrice
                              AND KitchenStatus = N'Chờ xác nhận'
                              AND ISNULL(Note, N'') COLLATE Latin1_General_100_BIN2 = @Note", conn, trans))
                        {
                            cmdCheckItem.Parameters.AddWithValue("@BillId", billId);
                            cmdCheckItem.Parameters.AddWithValue("@ProductId", productId);
                            cmdCheckItem.Parameters.AddWithValue("@UnitPrice", unitPrice);
                            cmdCheckItem.Parameters.Add("@Note", SqlDbType.NVarChar, 255).Value = note;
                            object detailObj = cmdCheckItem.ExecuteScalar();
                            if (detailObj != null && detailObj != DBNull.Value)
                            {
                                existingDraftDetailId = Convert.ToInt32(detailObj);
                            }
                        }

                        if (existingDraftDetailId != -1)
                        {
                            using (SqlCommand cmdUpdateDetail = new SqlCommand("UPDATE BillDetails SET Quantity = Quantity + @Quantity WHERE BillDetailId = @BillDetailId", conn, trans))
                            {
                                cmdUpdateDetail.Parameters.AddWithValue("@Quantity", quantity);
                                cmdUpdateDetail.Parameters.AddWithValue("@BillDetailId", existingDraftDetailId);
                                cmdUpdateDetail.ExecuteNonQuery();
                            }
                        }
                        else
                        {
                            using (SqlCommand cmdInsertDetail = new SqlCommand("INSERT INTO BillDetails (BillId, ProductId, Quantity, UnitPrice, Note, KitchenStatus) VALUES (@BillId, @ProductId, @Quantity, @UnitPrice, @Note, N'Chờ xác nhận')", conn, trans))
                            {
                                cmdInsertDetail.Parameters.AddWithValue("@BillId", billId);
                                cmdInsertDetail.Parameters.AddWithValue("@ProductId", productId);
                                cmdInsertDetail.Parameters.AddWithValue("@Quantity", quantity);
                                cmdInsertDetail.Parameters.AddWithValue("@UnitPrice", unitPrice);
                                cmdInsertDetail.Parameters.Add("@Note", SqlDbType.NVarChar, 255).Value = note;
                                cmdInsertDetail.ExecuteNonQuery();
                            }
                        }

                        // Cập nhật lại tổng tiền của hóa đơn
                        using (SqlCommand cmdUpdateTotal = new SqlCommand("UPDATE Bills SET TotalAmount = (SELECT ISNULL(SUM(Quantity * UnitPrice), 0) FROM BillDetails WHERE BillId = @BillId) WHERE BillId = @BillId", conn, trans))
                        {
                            cmdUpdateTotal.Parameters.AddWithValue("@BillId", billId);
                            cmdUpdateTotal.ExecuteNonQuery();
                        }

                        trans.Commit();
                    }
                    catch
                    {
                        trans.Rollback();
                        throw;
                    }
                }
            }
        }

        // Chuyển các món từ 'Chờ xác nhận' sang 'Chờ pha chế' để hiển thị lên màn hình Quầy Bar (KDS)
        public int SendTableOrderToKitchen(int tableId)
        {
            string query = @"
                UPDATE bd
                SET bd.KitchenStatus = N'Chờ pha chế'
                FROM BillDetails bd
                INNER JOIN Bills b ON bd.BillId = b.BillId
                WHERE b.TableId = @TableId AND b.Status = 0 AND bd.KitchenStatus = N'Chờ xác nhận'";
            return DatabaseHelper.ExecuteNonQuery(query, new SqlParameter[] { new SqlParameter("@TableId", tableId) });
        }

        // Khóa dòng món và hóa đơn trong suốt lúc kiểm tra và cập nhật số lượng.
        public bool RemoveBillDetailItem(RemoveQuantityRequestDTO removal, bool legacy)
        {
            int tableId = removal.TableId;
            int billDetailId = removal.BillDetailId;
            using (SqlConnection conn = DatabaseHelper.GetConnection())
            {
                conn.Open();
                using (SqlTransaction trans = conn.BeginTransaction())
                {
                    try
                    {
                        int billId, current;
                        string status;
                        using (var read = new SqlCommand(@"
                            SELECT d.BillId, d.Quantity, d.KitchenStatus
                            FROM Bills b WITH (UPDLOCK, HOLDLOCK)
                            JOIN BillDetails d WITH (UPDLOCK, HOLDLOCK) ON d.BillId = b.BillId
                            WHERE b.Status = 0 AND b.TableId = @Table AND d.BillDetailId = @Id", conn, trans))
                        {
                            read.Parameters.AddWithValue("@Table", tableId);
                            read.Parameters.AddWithValue("@Id", billDetailId);
                            using (var row = read.ExecuteReader())
                            {
                                if (!row.Read()) return false;
                                billId = row.GetInt32(0);
                                current = row.GetInt32(1);
                                status = row.GetString(2);
                            }
                        }

                        int count = legacy ? current : removal.Quantity;
                        if (count <= 0 || count > current ||
                            (!legacy && (removal.ExpectedQuantity != current || removal.KitchenStatus != status)))
                            return false;

                        // DELETE đã có trigger ghi nhật ký. UPDATE chỉ ghi phần thực sự hủy.
                        string sql = count == current
                            ? "DELETE FROM BillDetails WHERE BillDetailId = @Id"
                            : @"UPDATE BillDetails SET Quantity = Quantity - @Count
                                OUTPUT deleted.BillId, deleted.ProductId, @Count, N'Hủy món khỏi hóa đơn'
                                INTO AuditLogs (BillId, ProductId, DeletedQuantity, ActionType)
                                WHERE BillDetailId = @Id";
                        using (var change = new SqlCommand(sql, conn, trans))
                        {
                            change.Parameters.AddWithValue("@Id", billDetailId);
                            change.Parameters.AddWithValue("@Count", count);
                            change.ExecuteNonQuery();
                        }

                        int remainingCount = 0;
                        using (SqlCommand cmdCount = new SqlCommand("SELECT COUNT(*) FROM BillDetails WHERE BillId = @BillId", conn, trans))
                        {
                            cmdCount.Parameters.AddWithValue("@BillId", billId);
                            remainingCount = Convert.ToInt32(cmdCount.ExecuteScalar());
                        }

                        // Nếu hủy hết sạch các món trong bàn thì xóa hóa đơn rỗng và trả bàn về trạng thái 'Trống'
                        if (remainingCount == 0)
                        {
                            using (SqlCommand cmdDelBill = new SqlCommand("DELETE FROM Bills WHERE BillId = @BillId", conn, trans))
                            {
                                cmdDelBill.Parameters.AddWithValue("@BillId", billId);
                                cmdDelBill.ExecuteNonQuery();
                            }

                            using (SqlCommand cmdFreeTable = new SqlCommand("UPDATE Tables SET Status = N'Trống' WHERE TableId = @TableId", conn, trans))
                            {
                                cmdFreeTable.Parameters.AddWithValue("@TableId", tableId);
                                cmdFreeTable.ExecuteNonQuery();
                            }
                        }
                        else
                        {
                            using (SqlCommand cmdUpdateTotal = new SqlCommand("UPDATE Bills SET TotalAmount = (SELECT ISNULL(SUM(Quantity * UnitPrice), 0) FROM BillDetails WHERE BillId = @BillId) WHERE BillId = @BillId", conn, trans))
                            {
                                cmdUpdateTotal.Parameters.AddWithValue("@BillId", billId);
                                cmdUpdateTotal.ExecuteNonQuery();
                            }
                        }

                        trans.Commit();
                        return true;
                    }
                    catch
                    {
                        trans.Rollback();
                        throw;
                    }
                }
            }
        }

        // Giữ khóa tới khi chuyển/gộp xong. Bàn trống phải không có hóa đơn mở,
        // bàn có khách phải có đúng một hóa đơn mở, kể cả nếu sơ đồ trên POS đã cũ.
        private static bool TryReadTransferBills(SqlTransaction trans, int sourceTableId, int targetTableId,
            bool merge, out int sourceBillId, out int targetBillId)
        {
            sourceBillId = targetBillId = -1;
            if (sourceTableId == targetTableId) return false;

            const string sql = @"
                SELECT t.TableId, t.Status, COUNT(b.BillId), MAX(b.BillId)
                FROM Tables t WITH (UPDLOCK, HOLDLOCK)
                LEFT JOIN Bills b WITH (UPDLOCK, HOLDLOCK) ON b.TableId = t.TableId AND b.Status = 0
                WHERE t.TableId IN (@Source, @Target)
                GROUP BY t.TableId, t.Status";
            using (var cmd = new SqlCommand(sql, trans.Connection, trans))
            {
                cmd.Parameters.AddWithValue("@Source", sourceTableId);
                cmd.Parameters.AddWithValue("@Target", targetTableId);
                using (var reader = cmd.ExecuteReader())
                {
                    int tableCount = 0;
                    while (reader.Read())
                    {
                        tableCount++;
                        bool source = reader.GetInt32(0) == sourceTableId;
                        bool occupied = source || merge;
                        if (reader.GetString(1) != (occupied ? "Có khách" : "Trống") ||
                            reader.GetInt32(2) != (occupied ? 1 : 0)) return false;
                        if (source) sourceBillId = reader.GetInt32(3);
                        else if (merge) targetBillId = reader.GetInt32(3);
                    }
                    return tableCount == 2;
                }
            }
        }

        // Nghiệp vụ CHUYỂN BÀN: Đổi khách từ bàn hiện tại sang một bàn đang TRỐNG
        public bool MoveToEmptyTable(int sourceTableId, int targetTableId)
        {
            using (SqlConnection conn = DatabaseHelper.GetConnection())
            {
                conn.Open();
                using (SqlTransaction trans = conn.BeginTransaction())
                {
                    try
                    {
                        if (!TryReadTransferBills(trans, sourceTableId, targetTableId, false, out int sourceBillId, out _))
                            return false;

                        using (SqlCommand cmdMoveBill = new SqlCommand("UPDATE Bills SET TableId = @TargetTableId WHERE BillId = @BillId AND TableId = @SourceTableId AND Status = 0", conn, trans))
                        {
                            cmdMoveBill.Parameters.AddWithValue("@BillId", sourceBillId);
                            cmdMoveBill.Parameters.AddWithValue("@TargetTableId", targetTableId);
                            cmdMoveBill.Parameters.AddWithValue("@SourceTableId", sourceTableId);
                            if (cmdMoveBill.ExecuteNonQuery() != 1) return false;
                        }

                        using (SqlCommand cmdFreeSource = new SqlCommand("UPDATE Tables SET Status = N'Trống' WHERE TableId = @SourceTableId", conn, trans))
                        {
                            cmdFreeSource.Parameters.AddWithValue("@SourceTableId", sourceTableId);
                            if (cmdFreeSource.ExecuteNonQuery() != 1) return false;
                        }

                        using (SqlCommand cmdOccupyTarget = new SqlCommand("UPDATE Tables SET Status = N'Có khách' WHERE TableId = @TargetTableId", conn, trans))
                        {
                            cmdOccupyTarget.Parameters.AddWithValue("@TargetTableId", targetTableId);
                            if (cmdOccupyTarget.ExecuteNonQuery() != 1) return false;
                        }

                        trans.Commit();
                        return true;
                    }
                    catch
                    {
                        trans.Rollback();
                        throw;
                    }
                }
            }
        }

        // Nghiệp vụ GỘP BÀN: Dồn toàn bộ món của bàn nguồn vào bàn đích (cả 2 bàn đều đang CÓ KHÁCH)
        public bool MergeOccupiedTables(int sourceTableId, int targetTableId)
        {
            using (SqlConnection conn = DatabaseHelper.GetConnection())
            {
                conn.Open();
                using (SqlTransaction trans = conn.BeginTransaction())
                {
                    try
                    {
                        if (!TryReadTransferBills(trans, sourceTableId, targetTableId, true, out int sourceBillId, out int targetBillId))
                            return false;

                        // Chuyển toàn bộ các dòng món sang hóa đơn của bàn đích
                        using (SqlCommand cmdMoveDetails = new SqlCommand("UPDATE BillDetails SET BillId = @TargetBillId WHERE BillId = @SourceBillId", conn, trans))
                        {
                            cmdMoveDetails.Parameters.AddWithValue("@TargetBillId", targetBillId);
                            cmdMoveDetails.Parameters.AddWithValue("@SourceBillId", sourceBillId);
                            if (cmdMoveDetails.ExecuteNonQuery() < 1) return false;
                        }

                        // Tính lại tổng tiền cho bàn đích
                        using (SqlCommand cmdUpdateTargetTotal = new SqlCommand("UPDATE Bills SET TotalAmount = (SELECT ISNULL(SUM(Quantity * UnitPrice), 0) FROM BillDetails WHERE BillId = @TargetBillId) WHERE BillId = @TargetBillId", conn, trans))
                        {
                            cmdUpdateTargetTotal.Parameters.AddWithValue("@TargetBillId", targetBillId);
                            if (cmdUpdateTargetTotal.ExecuteNonQuery() != 1) return false;
                        }

                        // Xóa hóa đơn cũ của bàn nguồn và giải phóng bàn nguồn về 'Trống'
                        using (SqlCommand cmdDeleteOldBill = new SqlCommand("DELETE FROM Bills WHERE BillId = @SourceBillId", conn, trans))
                        {
                            cmdDeleteOldBill.Parameters.AddWithValue("@SourceBillId", sourceBillId);
                            if (cmdDeleteOldBill.ExecuteNonQuery() != 1) return false;
                        }

                        using (SqlCommand cmdFreeSource = new SqlCommand("UPDATE Tables SET Status = N'Trống' WHERE TableId = @SourceTableId", conn, trans))
                        {
                            cmdFreeSource.Parameters.AddWithValue("@SourceTableId", sourceTableId);
                            if (cmdFreeSource.ExecuteNonQuery() != 1) return false;
                        }

                        trans.Commit();
                        return true;
                    }
                    catch
                    {
                        trans.Rollback();
                        throw;
                    }
                }
            }
        }

        // Chốt thanh toán hóa đơn, lưu phương thức thanh toán (Tiền mặt / Chuyển khoản / Shopee / Grab) và trả bàn về 'Trống'
        public bool CheckoutTable(CheckoutRequestDTO request, out decimal finalAmount)
        {
            finalAmount = 0;
            if (request?.ExpectedItems == null || request.ExpectedItems.Count == 0 ||
                request.DiscountPercent < 0 || request.DiscountPercent > 100 ||
                string.IsNullOrWhiteSpace(request.PaymentMethod) || request.PaymentMethod.Length > 50)
                return false;

            var expected = new Dictionary<int, CheckoutItemDTO>();
            foreach (var item in request.ExpectedItems)
            {
                if (item == null || expected.ContainsKey(item.BillDetailId)) return false;
                expected.Add(item.BillDetailId, item);
            }

            using (SqlConnection conn = DatabaseHelper.GetConnection())
            {
                conn.Open();
                using (SqlTransaction trans = conn.BeginTransaction())
                {
                    try
                    {
                        // Giữ khóa từ khi đối chiếu tới khi đóng hóa đơn. Cùng một bàn
                        // có thể đã phục vụ khách mới khi yêu cầu thanh toán cũ đến nơi.
                        decimal rawTotal = 0;
                        using (var read = new SqlCommand(@"
                            SELECT b.BillId, d.BillDetailId, d.Quantity, d.UnitPrice, d.KitchenStatus
                            FROM Bills b WITH (UPDLOCK, HOLDLOCK)
                            LEFT JOIN BillDetails d WITH (UPDLOCK, HOLDLOCK) ON d.BillId = b.BillId
                            WHERE b.TableId = @TableId AND b.Status = 0", conn, trans))
                        {
                            read.Parameters.AddWithValue("@TableId", request.TableId);
                            using (var row = read.ExecuteReader())
                            {
                                while (row.Read())
                                {
                                    if (row.GetInt32(0) != request.BillId || row.IsDBNull(1) ||
                                        !expected.TryGetValue(row.GetInt32(1), out var item)) return false;

                                    int quantity = row.GetInt32(2);
                                    decimal price = row.GetDecimal(3);
                                    string status = row.GetString(4);
                                    if (quantity != item.Quantity || price != item.UnitPrice ||
                                        (status != "Chờ pha chế" && status != "Đã phục vụ")) return false;

                                    rawTotal += quantity * price;
                                    expected.Remove(item.BillDetailId);
                                }
                            }
                        }
                        if (expected.Count != 0) return false;

                        decimal total = BillTotals.AfterDiscount(rawTotal, request.DiscountPercent);

                        // Cập nhật trạng thái hóa đơn Status = 1 (Đã thanh toán) và lưu loại tiền thanh toán
                        using (SqlCommand cmdCloseBill = new SqlCommand("UPDATE Bills SET CheckOutTime = GETDATE(), DiscountPercent = @Discount, TotalAmount = @FinalAmount, PaymentMethod = @Method, Status = 1 WHERE BillId = @BillId AND TableId = @TableId AND Status = 0", conn, trans))
                        {
                            cmdCloseBill.Parameters.AddWithValue("@Discount", request.DiscountPercent);
                            cmdCloseBill.Parameters.AddWithValue("@FinalAmount", total);
                            cmdCloseBill.Parameters.AddWithValue("@Method", request.PaymentMethod);
                            cmdCloseBill.Parameters.AddWithValue("@BillId", request.BillId);
                            cmdCloseBill.Parameters.AddWithValue("@TableId", request.TableId);
                            if (cmdCloseBill.ExecuteNonQuery() != 1) return false;
                        }

                        // Giải phóng bàn về trạng thái 'Trống' sau khi khách thanh toán rời đi
                        using (SqlCommand cmdFreeTable = new SqlCommand("UPDATE Tables SET Status = N'Trống' WHERE TableId = @TableId", conn, trans))
                        {
                            cmdFreeTable.Parameters.AddWithValue("@TableId", request.TableId);
                            if (cmdFreeTable.ExecuteNonQuery() != 1) return false;
                        }

                        trans.Commit();
                        finalAmount = total;
                        return true;
                    }
                    catch
                    {
                        trans.Rollback();
                        throw;
                    }
                }
            }
        }

        // Khách có thể trả tiền trước. Món chỉ rời KDS khi đã pha xong hoặc bị hủy.
        public DataTable GetPendingKitchenItems()
        {
            string query = @"
                SELECT bd.BillDetailId AS [Mã], t.TableName AS [Bàn / Đơn], p.ProductName AS [Tên món cần pha], 
                       bd.Quantity AS [Số lượng], FORMAT(b.CheckInTime, 'HH:mm:ss') AS [Giờ gọi], bd.KitchenStatus AS [Trạng thái],
                       ISNULL(bd.Note, N'') AS [Ghi chú]
                FROM BillDetails bd
                INNER JOIN Bills b ON bd.BillId = b.BillId
                INNER JOIN Tables t ON b.TableId = t.TableId
                INNER JOIN Products p ON bd.ProductId = p.ProductId
                WHERE bd.KitchenStatus = N'Chờ pha chế'
                ORDER BY bd.BillDetailId ASC";
            return DatabaseHelper.ExecuteQuery(query);
        }

        // Đánh dấu hoàn thành pha chế trên màn hình KDS
        public void MarkKitchenItemDone(int billDetailId)
        {
            string query = "UPDATE BillDetails SET KitchenStatus = N'Đã phục vụ' WHERE BillDetailId = @Id";
            DatabaseHelper.ExecuteNonQuery(query, new SqlParameter[] { new SqlParameter("@Id", billDetailId) });
        }

        private static DateTime ConvertUtcToLocalSafe(DateTime dt)
        {
            if (dt == default(DateTime) || dt.Year < 2000)
                return DateTime.Now;
            if (dt.Kind == DateTimeKind.Utc)
                return dt.ToLocalTime();
            if (dt.Kind == DateTimeKind.Unspecified)
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
            return dt;
        }

        // Tiếp nhận và đồng bộ hóa đơn ngoại tuyến (chống lưu trùng theo ClientTxId & ghi nhận xung đột bàn vào AuditLogs)
        public OfflineSyncResponseDTO SyncOfflineTransaction(OfflineBillSyncDTO tx, string sessionUsername)
        {
            if (tx == null || tx.ClientTxId == Guid.Empty)
                throw new ArgumentException("Mã giao dịch ClientTxId không hợp lệ!");
            if (tx.Items == null || tx.Items.Count == 0)
                throw new ArgumentException("Hóa đơn ngoại tuyến phải có ít nhất 1 món!");
            if (tx.DiscountPercent < 0 || tx.DiscountPercent > 100)
                throw new ArgumentException("Phần trăm giảm giá không hợp lệ (phải từ 0 đến 100)!");

            foreach (OfflineBillItemDTO item in tx.Items)
            {
                if (item == null || item.ProductId <= 0 || item.Quantity <= 0)
                    throw new ArgumentException("Chi tiết món trong hóa đơn ngoại tuyến không hợp lệ (ProductId hoặc Quantity <= 0)!");
            }

            string paymentMethod = string.IsNullOrWhiteSpace(tx.PaymentMethod) ? "Tiền mặt" : tx.PaymentMethod.Trim();
            DateTime checkInTime = ConvertUtcToLocalSafe(tx.CheckInTimeUtc);
            DateTime checkOutTime = ConvertUtcToLocalSafe(tx.CheckOutTimeUtc);
            if (checkOutTime < checkInTime)
                checkOutTime = checkInTime;

            try
            {
                using (SqlConnection conn = DatabaseHelper.GetConnection())
                {
                    conn.Open();
                    using (SqlTransaction trans = conn.BeginTransaction())
                    {
                        try
                        {
                            // 1. Kiểm tra trùng lặp ClientTxId (Idempotency)
                            using (SqlCommand cmdCheckDup = new SqlCommand(
                                "SELECT TOP 1 BillId FROM Bills WITH (UPDLOCK, HOLDLOCK) WHERE ClientTxId = @ClientTxId",
                                conn, trans))
                            {
                                cmdCheckDup.Parameters.AddWithValue("@ClientTxId", tx.ClientTxId);
                                object dupObj = cmdCheckDup.ExecuteScalar();
                                if (dupObj != null && dupObj != DBNull.Value)
                                {
                                    int existingBillId = Convert.ToInt32(dupObj);
                                    trans.Commit();
                                    return new OfflineSyncResponseDTO
                                    {
                                        ClientTxId = tx.ClientTxId,
                                        IsDuplicate = true,
                                        HasConflict = false,
                                        ServerBillId = existingBillId,
                                        Message = $"Đơn đã được đồng bộ trước đó (Hóa đơn #{existingBillId})."
                                    };
                                }
                            }

                            // 2. Xác định bàn & kiểm tra xung đột bàn (KHÔNG chạm hóa đơn đang mở hay đổi trạng thái bàn)
                            int resolvedTableId = -1;
                            string resolvedTableName = "";
                            string tableStatus = "";

                            if (tx.TableId > 0)
                            {
                                using (SqlCommand cmdTableById = new SqlCommand(
                                    "SELECT TableId, TableName, Status FROM Tables WHERE TableId = @TableId",
                                    conn, trans))
                                {
                                    cmdTableById.Parameters.AddWithValue("@TableId", tx.TableId);
                                    using (SqlDataReader rdr = cmdTableById.ExecuteReader())
                                    {
                                        if (rdr.Read())
                                        {
                                            resolvedTableId = Convert.ToInt32(rdr["TableId"]);
                                            resolvedTableName = rdr["TableName"].ToString();
                                            tableStatus = rdr["Status"].ToString();
                                        }
                                    }
                                }
                            }

                            if (resolvedTableId == -1 && !string.IsNullOrWhiteSpace(tx.TableName))
                            {
                                using (SqlCommand cmdTableByName = new SqlCommand(
                                    "SELECT TOP 1 TableId, TableName, Status FROM Tables WHERE TableName = @TableName",
                                    conn, trans))
                                {
                                    cmdTableByName.Parameters.AddWithValue("@TableName", tx.TableName.Trim());
                                    using (SqlDataReader rdr = cmdTableByName.ExecuteReader())
                                    {
                                        if (rdr.Read())
                                        {
                                            resolvedTableId = Convert.ToInt32(rdr["TableId"]);
                                            resolvedTableName = rdr["TableName"].ToString();
                                            tableStatus = rdr["Status"].ToString();
                                        }
                                    }
                                }
                            }

                            if (resolvedTableId == -1)
                                throw new InvalidOperationException($"Không tìm thấy bàn/kênh (TableId={tx.TableId}, TableName='{tx.TableName}') trên máy chủ!");

                            int openBillCount = 0;
                            using (SqlCommand cmdOpenBills = new SqlCommand(
                                "SELECT COUNT(1) FROM Bills WHERE TableId = @TableId AND Status = 0",
                                conn, trans))
                            {
                                cmdOpenBills.Parameters.AddWithValue("@TableId", resolvedTableId);
                                openBillCount = Convert.ToInt32(cmdOpenBills.ExecuteScalar());
                            }

                            bool hasConflict = openBillCount > 0 || !string.Equals(tableStatus, "Trống", StringComparison.OrdinalIgnoreCase);

                            // 3. Người thu tiền có thể khác người đang đồng bộ sau khi đổi ca.
                            // Chỉ dùng phiên hiện tại cho bản ghi cũ không lưu tên thu ngân.
                            object userIdParam = DBNull.Value;
                            string lookupUser = string.IsNullOrWhiteSpace(tx.StaffUsername)
                                ? sessionUsername?.Trim() : tx.StaffUsername.Trim();

                            if (!string.IsNullOrEmpty(lookupUser))
                            {
                                using (SqlCommand cmdUser = new SqlCommand(
                                    "SELECT TOP 1 UserId FROM Users WHERE Username = @Username",
                                    conn, trans))
                                {
                                    cmdUser.Parameters.AddWithValue("@Username", lookupUser);
                                    object uObj = cmdUser.ExecuteScalar();
                                    if (uObj != null && uObj != DBNull.Value)
                                        userIdParam = Convert.ToInt32(uObj);
                                }
                            }

                            // 4. Xác thực từng ProductId & tính lại TotalAmount phía Server
                            decimal rawTotal = 0m;
                            int totalQty = 0;
                            var validatedItems = new List<(int ProductId, int Quantity, decimal UnitPrice, string Note)>(tx.Items.Count);

                            foreach (OfflineBillItemDTO item in tx.Items)
                            {
                                object priceObj;
                                using (SqlCommand cmdProd = new SqlCommand(
                                    "SELECT Price FROM Products WHERE ProductId = @ProductId",
                                    conn, trans))
                                {
                                    cmdProd.Parameters.AddWithValue("@ProductId", item.ProductId);
                                    priceObj = cmdProd.ExecuteScalar();
                                }

                                if (priceObj == null || priceObj == DBNull.Value)
                                    throw new InvalidOperationException($"Món #{item.ProductId} ({item.ProductName}) không tồn tại trong hệ thống!");

                                decimal dbPrice = Convert.ToDecimal(priceObj);
                                decimal unitPrice = item.UnitPrice >= 0 ? item.UnitPrice : dbPrice;
                                rawTotal += unitPrice * item.Quantity;
                                totalQty += item.Quantity;
                                if (item.Note?.Length > 255)
                                    throw new ArgumentException("Ghi chú món tối đa 255 ký tự.");
                                validatedItems.Add((item.ProductId, item.Quantity, unitPrice, item.Note ?? ""));
                            }

                            decimal finalAmount = BillTotals.AfterDiscount(rawTotal, tx.DiscountPercent);

                            // 5. Chèn hóa đơn đã thanh toán (Status = 1) kèm ClientTxId
                            int newBillId;
                            using (SqlCommand cmdInsertBill = new SqlCommand(@"
                                INSERT INTO Bills (TableId, UserId, CheckInTime, CheckOutTime, DiscountPercent, TotalAmount, PaymentMethod, Status, ClientTxId)
                                OUTPUT INSERTED.BillId
                                VALUES (@TableId, @UserId, @CheckInTime, @CheckOutTime, @DiscountPercent, @TotalAmount, @PaymentMethod, 1, @ClientTxId)",
                                conn, trans))
                            {
                                cmdInsertBill.Parameters.AddWithValue("@TableId", resolvedTableId);
                                cmdInsertBill.Parameters.AddWithValue("@UserId", userIdParam);
                                cmdInsertBill.Parameters.AddWithValue("@CheckInTime", checkInTime);
                                cmdInsertBill.Parameters.AddWithValue("@CheckOutTime", checkOutTime);
                                cmdInsertBill.Parameters.AddWithValue("@DiscountPercent", tx.DiscountPercent);
                                cmdInsertBill.Parameters.AddWithValue("@TotalAmount", finalAmount);
                                cmdInsertBill.Parameters.AddWithValue("@PaymentMethod", paymentMethod);
                                cmdInsertBill.Parameters.AddWithValue("@ClientTxId", tx.ClientTxId);
                                newBillId = Convert.ToInt32(cmdInsertBill.ExecuteScalar());
                            }

                            // 6. Chèn chi tiết món với KitchenStatus = 'Đã phục vụ' để không đẩy nhầm sang KDS
                            foreach (var vItem in validatedItems)
                            {
                                using (SqlCommand cmdInsertDetail = new SqlCommand(@"
                                    INSERT INTO BillDetails (BillId, ProductId, Quantity, UnitPrice, Note, KitchenStatus)
                                    VALUES (@BillId, @ProductId, @Quantity, @UnitPrice, @Note, N'Đã phục vụ')",
                                    conn, trans))
                                {
                                    cmdInsertDetail.Parameters.AddWithValue("@BillId", newBillId);
                                    cmdInsertDetail.Parameters.AddWithValue("@ProductId", vItem.ProductId);
                                    cmdInsertDetail.Parameters.AddWithValue("@Quantity", vItem.Quantity);
                                    cmdInsertDetail.Parameters.AddWithValue("@UnitPrice", vItem.UnitPrice);
                                    cmdInsertDetail.Parameters.Add("@Note", SqlDbType.NVarChar, 255).Value = vItem.Note;
                                    cmdInsertDetail.ExecuteNonQuery();
                                }
                            }

                            // 7. Ghi AuditLogs nếu phát hiện xung đột bàn
                            if (hasConflict)
                            {
                                using (SqlCommand cmdAudit = new SqlCommand(@"
                                    INSERT INTO AuditLogs (BillId, ProductId, DeletedQuantity, ActionType, LogTime)
                                    VALUES (@BillId, @ProductId, @TotalQty, N'Xung đột đồng bộ Offline', GETDATE())",
                                    conn, trans))
                                {
                                    cmdAudit.Parameters.AddWithValue("@BillId", newBillId);
                                    cmdAudit.Parameters.AddWithValue("@ProductId", validatedItems[0].ProductId);
                                    cmdAudit.Parameters.AddWithValue("@TotalQty", totalQty);
                                    cmdAudit.ExecuteNonQuery();
                                }
                            }

                            trans.Commit();

                            return new OfflineSyncResponseDTO
                            {
                                ClientTxId = tx.ClientTxId,
                                IsDuplicate = false,
                                HasConflict = hasConflict,
                                ServerBillId = newBillId,
                                Message = hasConflict
                                    ? $"Đã đồng bộ thành Hóa đơn #{newBillId} tại {resolvedTableName} (phát hiện xung đột bàn đang mở, đã ghi AuditLogs)."
                                    : $"Đã đồng bộ thành công Hóa đơn #{newBillId} tại {resolvedTableName}."
                            };
                        }
                        catch
                        {
                            try { trans.Rollback(); } catch { }
                            throw;
                        }
                    }
                }
            }
            catch (SqlException ex) when (ex.Number == 2601 || ex.Number == 2627)
            {
                // Bắt race-condition ở tầng chỉ mục duy nhất UQ_Bills_ClientTxId
                object obj = DatabaseHelper.ExecuteScalar(
                    "SELECT TOP 1 BillId FROM Bills WHERE ClientTxId = @ClientTxId",
                    new SqlParameter[] { new SqlParameter("@ClientTxId", tx.ClientTxId) });
                // Không xác nhận thành công nếu không tìm được hóa đơn để client còn thử lại.
                if (obj == null || obj == DBNull.Value || Convert.ToInt32(obj) <= 0) throw;
                int existingBillId = Convert.ToInt32(obj);

                return new OfflineSyncResponseDTO
                {
                    ClientTxId = tx.ClientTxId,
                    IsDuplicate = true,
                    HasConflict = false,
                    ServerBillId = existingBillId,
                    Message = $"Đơn đã được đồng bộ trước đó (Hóa đơn #{existingBillId})."
                };
            }
        }
    }
}
