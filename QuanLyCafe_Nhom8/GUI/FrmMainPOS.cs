using Protocol;
using QuanLyCafe_Nhom8.Services;
using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace QuanLyCafe_Nhom8.GUI
{
    public partial class FrmMainPOS : Form
    {
        private enum Channel { DineIn, TakeAway, ShopeeXanh, Grab }
        private const string StatusEmpty = "Trống";

        // Sử dụng NetworkClient (TCP/UDP Length-Prefix 4 byte)
        private readonly NetworkClient _netClient = NetworkClient.Instance;
        private List<ProductDTO> _allProducts = new List<ProductDTO>();
        private List<TableDTO> _cachedTables = new List<TableDTO>();
        private readonly Dictionary<int, int> _tableDiscounts = new Dictionary<int, int>();

        private int _selectedTableId = -1;
        private string _selectedTableName = "";
        private Channel _currentChannel = Channel.DineIn;
        private decimal _currentRawTotal = 0;
        private int _approvedDiscountPercent = 0;

        // Cờ chống spam MessageBox lỗi liên tiếp khi mất kết nối Server
        private DateTime _lastNetErrorShownUtc = DateTime.MinValue;
        private bool _isShowingNetError = false;

        private decimal FinalTotal => _currentRawTotal - (_currentRawTotal * _approvedDiscountPercent / 100m);

        public FrmMainPOS()
        {
            InitializeComponent();
            BuildModernPosInterface();

            _netClient.Start();
            _netClient.OnServerEventReceived += OnTcpServerEventReceived;

            this.Shown += async (s, e) =>
            {
                await LoadInitialDataAsync();
            };
        }

        private async Task LoadInitialDataAsync()
        {
            try
            {
                Task<List<ProductDTO>> productsTask = _netClient.GetActiveProductsAsync();
                Task<List<TableDTO>> tablesTask = _netClient.GetAllTablesAsync();
                await Task.WhenAll(productsTask, tablesTask);

                if (this.IsDisposed) return;

                _allProducts = productsTask.Result;
                BindProductList(_allProducts);
                _cachedTables = tablesTask.Result;
                await SwitchChannelTabAsync(Channel.DineIn, reloadFromDb: false);
            }
            catch (Exception ex)
            {
                ShowNetworkErrorThrottled("Không thể tải dữ liệu ban đầu từ CafeServer: " + ex.Message);
            }
        }

        // Lắng nghe sự kiện Realtime từ TCP Server đẩy về (< 1 giây)
        private void OnTcpServerEventReceived(MsgType msgType, string payload)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;

            this.BeginInvoke(new Action(async () =>
            {
                if (this.IsDisposed) return;

                if (msgType == MsgType.TABLE_STATUS_CHANGED || msgType == MsgType.KDS_ITEM_DONE)
                {
                    await RefreshAllAsync(reloadTablesFromDb: true);
                }
                else if (msgType == MsgType.MENU_UPDATED)
                {
                    await LoadAllProductsAsync();
                }
            }));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _netClient.OnServerEventReceived -= OnTcpServerEventReceived;
            base.OnFormClosing(e);
        }

        // ==================== HÀM KIỂM TRA & LÀM MỚI DỮ LIỆU ====================

        private static void Warn(string msg) =>
            MessageBox.Show(msg, "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Warning);

        private static void Info(string msg, string title = "Thông báo") =>
            MessageBox.Show(msg, title, MessageBoxButtons.OK, MessageBoxIcon.Information);

        private static void ShowError(string msg, string title = "Lỗi") =>
            MessageBox.Show(msg, title, MessageBoxButtons.OK, MessageBoxIcon.Error);

        private void ShowNetworkErrorThrottled(string msg)
        {
            if (this.IsDisposed || _isShowingNetError) return;
            if ((DateTime.UtcNow - _lastNetErrorShownUtc).TotalSeconds < 5) return;

            _isShowingNetError = true;
            _lastNetErrorShownUtc = DateTime.UtcNow;
            try
            {
                ShowError(msg, "Lỗi kết nối mạng");
            }
            finally
            {
                _isShowingNetError = false;
            }
        }

        private bool EnsureHasBill(string warningMessage)
        {
            if (_selectedTableId == -1 || _currentRawTotal <= 0)
            {
                Warn(warningMessage);
                return false;
            }
            return true;
        }

        private async Task RefreshAllAsync(bool reloadTablesFromDb = true)
        {
            await LoadTablesToBoardAsync(reloadTablesFromDb);
            await LoadBillForSelectedTableAsync();
        }

        private static Channel GetChannel(string tableName)
        {
            if (string.IsNullOrEmpty(tableName)) return Channel.DineIn;
            bool Starts(string prefix) => tableName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

            if (Starts("Mang về")) return Channel.TakeAway;
            if (Starts("Shopee") || Starts("XanhSM")) return Channel.ShopeeXanh;
            if (Starts("Grab")) return Channel.Grab;
            return Channel.DineIn;
        }

        // Kiểm tra món trên dòng hiện tại đã gửi xuống quầy pha chế hay chưa
        private bool IsItemSentToKitchen(DataGridViewRow row)
        {
            if (row == null) return false;

            foreach (DataGridViewCell cell in row.Cells)
            {
                if (cell.Value == null) continue;

                if (cell.Value is bool isSentBool)
                {
                    return isSentBool;
                }

                string val = cell.Value.ToString().Trim().ToLowerInvariant();

                if (val.Contains("nháp") || val.Contains("chưa gửi") || val.Contains("mới gọi") || val.Contains("chờ xác nhận"))
                {
                    return false;
                }

                if (val.Contains("đã gửi") || val.Contains("chờ pha") || val.Contains("đang pha") ||
                    val.Contains("đang làm") || val.Contains("hoàn thành") || val.Contains("đã xong") ||
                    val.Contains("pha chế") || val.Contains("đã phục vụ"))
                {
                    return true;
                }
            }

            return false;
        }

        // ==================== XỬ LÝ SƠ ĐỒ BÀN & THỰC ĐƠN ====================

        // Giữ chữ ký void để nút Tab bên FrmMainPOS.Layout.cs không cần sửa
        private void SwitchChannelTab(Channel channel, bool reloadFromDb = false)
        {
            _ = SwitchChannelTabAsync(channel, reloadFromDb);
        }

        private async Task SwitchChannelTabAsync(Channel channel, bool reloadFromDb = false)
        {
            _currentChannel = channel;
            HighlightTabs(_mainTabButtons, channel);

            if (cboPaymentMethod != null && cboPaymentMethod.Items.Count >= 4)
            {
                if (channel == Channel.ShopeeXanh) cboPaymentMethod.SelectedIndex = 2;
                else if (channel == Channel.Grab) cboPaymentMethod.SelectedIndex = 3;
                else cboPaymentMethod.SelectedIndex = 0;
            }

            await LoadTablesToBoardAsync(reloadFromDb);
        }

        private async Task LoadTablesToBoardAsync(bool reloadFromDb = false)
        {
            try
            {
                if (reloadFromDb || _cachedTables.Count == 0)
                {
                    _cachedTables = await _netClient.GetAllTablesAsync();
                }

                if (this.IsDisposed) return;

                ClearAndDispose(flpTables);
                flpTables.SuspendLayout();

                foreach (TableDTO table in _cachedTables)
                {
                    if (GetChannel(table.TableName) != _currentChannel) continue;

                    bool isEmpty = table.Status == StatusEmpty;
                    bool isSelected = table.TableId == _selectedTableId;
                    string title = isSelected
                        ? $"✔ {table.TableName}\n({table.Status})"
                        : $"{table.TableName}\n({table.Status})";

                    Button btn = MakeButton(
                        title,
                        Point.Empty,
                        new Size(128, 96),
                        isEmpty ? Theme.Green : Theme.Orange,
                        TableButton_Click);

                    btn.Margin = new Padding(6);
                    btn.Tag = table;
                    btn.FlatAppearance.BorderSize = isSelected ? 4 : 0;
                    btn.FlatAppearance.BorderColor = Theme.Brown;

                    flpTables.Controls.Add(btn);
                }

                flpTables.ResumeLayout();
            }
            catch (Exception ex)
            {
                ShowNetworkErrorThrottled("Lỗi tải sơ đồ bàn: " + ex.Message);
            }
        }

        // Giữ chữ ký void gọi ngầm Async để tương thích nút Mở Thực đơn ở Layout
        private void LoadAllProducts()
        {
            _ = LoadAllProductsAsync();
        }

        private async Task LoadAllProductsAsync()
        {
            try
            {
                var products = await _netClient.GetActiveProductsAsync();
                if (this.IsDisposed) return;

                _allProducts = products;
                BindProductList(_allProducts);
            }
            catch (Exception ex)
            {
                ShowNetworkErrorThrottled("Lỗi tải danh sách thực đơn: " + ex.Message);
            }
        }

        private void BindProductList(List<ProductDTO> list)
        {
            cboProducts.DataSource = null;
            cboProducts.DataSource = list;
            cboProducts.DisplayMember = "ProductName";
            cboProducts.ValueMember = "ProductId";
        }

        private void txtSearchProduct_TextChanged(object sender, EventArgs e)
        {
            string keyword = txtSearchProduct.Text.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(keyword))
            {
                BindProductList(_allProducts);
                return;
            }

            List<ProductDTO> filtered = _allProducts
                .Where(p => p.ProductName.ToLowerInvariant().Contains(keyword))
                .ToList();
            BindProductList(filtered);
        }

        private async void TableButton_Click(object sender, EventArgs e)
        {
            if ((sender as Button)?.Tag is TableDTO table)
            {
                _selectedTableId = table.TableId;
                _selectedTableName = table.TableName;

                _approvedDiscountPercent = _tableDiscounts.TryGetValue(_selectedTableId, out int savedDiscount) ? savedDiscount : 0;
                nudDiscount.Value = _approvedDiscountPercent;

                lblSelectedTable.Text = $"ĐANG PHỤC VỤ: {_selectedTableName.ToUpper()} ({table.Status})";
                picVietQR.Image = null;

                await LoadTablesToBoardAsync(reloadFromDb: false);
                await LoadBillForSelectedTableAsync();
            }
        }

        private async Task LoadBillForSelectedTableAsync()
        {
            int targetTableId = _selectedTableId;
            if (targetTableId == -1) return;

            try
            {
                DataTable dt = await _netClient.GetBillDetailsByTableAsync(targetTableId);

                // Nếu trong lúc chờ mạng mà thu ngân đã bấm sang bàn khác thì bỏ qua kết quả cũ
                if (this.IsDisposed || targetTableId != _selectedTableId) return;

                dgvBillDetails.DataSource = dt;
                if (dgvBillDetails.Columns["BillDetailId"] != null)
                {
                    dgvBillDetails.Columns["BillDetailId"].Visible = false;
                    if (dgvBillDetails.Columns["Đơn giá"] != null)
                    {
                        dgvBillDetails.Columns["Đơn giá"].DefaultCellStyle.Format = "N0";
                        dgvBillDetails.Columns["Đơn giá"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                    }
                    if (dgvBillDetails.Columns["Thành tiền"] != null)
                    {
                        dgvBillDetails.Columns["Thành tiền"].DefaultCellStyle.Format = "N0";
                        dgvBillDetails.Columns["Thành tiền"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                    }
                    if (dgvBillDetails.Columns["Ghi chú"] != null)
                    {
                        dgvBillDetails.Columns["Ghi chú"].DefaultCellStyle.ForeColor = Color.FromArgb(176, 48, 42);
                        dgvBillDetails.Columns["Ghi chú"].DefaultCellStyle.Font = new Font("Segoe UI", 9f, FontStyle.Italic);
                    }
                }

                _currentRawTotal = 0;
                foreach (DataRow row in dt.Rows)
                {
                    _currentRawTotal += Convert.ToDecimal(row["Thành tiền"]);
                }

                if (_currentRawTotal <= 0)
                {
                    _approvedDiscountPercent = 0;
                    _tableDiscounts.Remove(_selectedTableId);
                    nudDiscount.Value = 0;
                }

                UpdateTotalDisplay();
            }
            catch (Exception ex)
            {
                ShowNetworkErrorThrottled("Lỗi tải chi tiết hóa đơn: " + ex.Message);
            }
        }

        private void UpdateTotalDisplay()
        {
            lblTotalAmount.Text = _approvedDiscountPercent > 0
                ? $"TỔNG THANH TOÁN (Giảm {_approvedDiscountPercent}%): {FinalTotal:N0} VNĐ"
                : $"TỔNG THANH TOÁN: {FinalTotal:N0} VNĐ";
        }

        // ==================== SỰ KIỆN NGHIỆP VỤ POS QUA TCP NETWORKCLIENT ====================

        private async void btnAddItem_Click(object sender, EventArgs e)
        {
            if (_selectedTableId == -1)
            {
                Warn("Vui lòng chọn một bàn / đơn trước khi gọi món!");
                return;
            }
            if (cboProducts.SelectedValue == null)
            {
                Warn("Không tìm thấy món phù hợp!");
                return;
            }

            Button btn = sender as Button;
            try
            {
                if (btn != null) btn.Enabled = false;
                int productId = Convert.ToInt32(cboProducts.SelectedValue);
                int quantity = Convert.ToInt32(nudQuantity.Value);
                string note = txtNote != null ? txtNote.Text.Trim() : "";

                await _netClient.AddItemToTableAsync(_selectedTableId, productId, quantity, note);

                if (txtNote != null) txtNote.Clear();
                nudQuantity.Value = 1;
                await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                ShowError("Lỗi khi thêm món: " + ex.Message);
            }
            finally
            {
                if (btn != null && !btn.IsDisposed) btn.Enabled = true;
            }
        }

        private async void btnSendKitchen_Click(object sender, EventArgs e)
        {
            if (!EnsureHasBill("Chưa có món nào trong bàn để gửi pha chế!")) return;

            Button btn = sender as Button;
            try
            {
                if (btn != null) btn.Enabled = false;
                int sentCount = await _netClient.SendTableOrderToKitchenAsync(_selectedTableId, _selectedTableName);
                if (sentCount > 0)
                {
                    SmartPaymentService.PlaySuccessSound();
                    await LoadBillForSelectedTableAsync();
                    Info($"Đã đẩy {sentCount} món của [{_selectedTableName}] qua TCP Socket xuống màn hình Quầy Pha Chế!", "Đã gửi pha chế (TCP)");
                }
                else
                {
                    Info("Tất cả các món của bàn này đều đã được gửi pha chế trước đó!");
                }
            }
            catch (Exception ex)
            {
                ShowError("Lỗi khi gửi pha chế: " + ex.Message);
            }
            finally
            {
                if (btn != null && !btn.IsDisposed) btn.Enabled = true;
            }
        }

        private async void btnRemoveItem_Click(object sender, EventArgs e)
        {
            if (_selectedTableId == -1 || dgvBillDetails.CurrentRow == null)
            {
                Warn("Vui lòng chọn một món trong bảng hóa đơn để hủy!");
                return;
            }

            int billDetailId = Convert.ToInt32(dgvBillDetails.CurrentRow.Cells["BillDetailId"].Value);
            string itemName = dgvBillDetails.CurrentRow.Cells["Tên món"].Value.ToString();
            bool isSentToKitchen = IsItemSentToKitchen(dgvBillDetails.CurrentRow);
            string managerName = "";

            // Chỉ món ĐÃ GỬI PHA CHẾ mới bắt buộc nhập tài khoản Quản lý/Admin để duyệt hủy
            if (isSentToKitchen)
            {
                ManagerVerifyResponseDTO approval = await RequestManagerApprovalDialogAsync(
                    $"Hủy món ĐÃ GỬI PHA CHẾ [{itemName}] tại {_selectedTableName}");
                if (!approval.IsApproved)
                {
                    return;
                }
                managerName = approval.ManagerFullName;
            }

            try
            {
                await _netClient.RemoveBillDetailItemAsync(billDetailId, _selectedTableId, _selectedTableName, itemName, isSentToKitchen, managerName);
                await RefreshAllAsync();

                if (isSentToKitchen)
                {
                    Info($"Đã hủy món [{itemName}] (Duyệt bởi Quản lý: {managerName}).\nCảnh báo hủy món đã được phát qua Kênh Chat Nội Bộ TCP!", "Đã hủy món");
                }
            }
            catch (Exception ex)
            {
                ShowError("Lỗi khi hủy món: " + ex.Message);
            }
        }

        private async void btnApplyDiscount_Click(object sender, EventArgs e)
        {
            if (!EnsureHasBill("Bàn chưa có hóa đơn để áp dụng giảm giá!")) return;

            int requestedDiscount = Convert.ToInt32(nudDiscount.Value);
            if (requestedDiscount == 0)
            {
                _approvedDiscountPercent = 0;
                _tableDiscounts.Remove(_selectedTableId);
                UpdateTotalDisplay();
                return;
            }

            ManagerVerifyResponseDTO approval = await RequestManagerApprovalDialogAsync(
                $"Giảm giá {requestedDiscount}% cho {_selectedTableName}");
            if (!approval.IsApproved)
            {
                nudDiscount.Value = _approvedDiscountPercent;
                return;
            }

            _approvedDiscountPercent = requestedDiscount;
            _tableDiscounts[_selectedTableId] = requestedDiscount;
            UpdateTotalDisplay();
            Info($"Đã duyệt giảm giá {_approvedDiscountPercent}% bởi Quản lý: {approval.ManagerFullName}!", "Thành công");
        }

        private async void btnMoveTable_Click(object sender, EventArgs e)
        {
            if (!EnsureHasBill("Vui lòng chọn bàn đang có khách cần chuyển đi!")) return;

            TableDTO targetTable = ShowVisualTableSelectorDialog(isMoveToEmptyMode: true);
            if (targetTable == null) return;

            try
            {
                int oldTableId = _selectedTableId;
                await _netClient.MoveToEmptyTableAsync(oldTableId, targetTable.TableId);

                if (_tableDiscounts.TryGetValue(oldTableId, out int discount))
                {
                    _tableDiscounts.Remove(oldTableId);
                                        _tableDiscounts[targetTable.TableId] = discount;
                }

                _selectedTableId = targetTable.TableId;
                _selectedTableName = targetTable.TableName;
                await RefreshAllAsync();
                Info($"Đã chuyển sang [{_selectedTableName}] thành công!", "Chuyển bàn hoàn tất");
            }
            catch (Exception ex)
            {
                ShowError("Lỗi khi chuyển bàn: " + ex.Message);
            }
        }

        private async void btnMergeTable_Click(object sender, EventArgs e)
        {
            if (!EnsureHasBill("Vui lòng chọn bàn đang có khách cần gộp!")) return;

            TableDTO targetTable = ShowVisualTableSelectorDialog(isMoveToEmptyMode: false);
            if (targetTable == null) return;

            try
            {
                int sourceTableId = _selectedTableId;
                await _netClient.MergeOccupiedTablesAsync(sourceTableId, targetTable.TableId);

                _tableDiscounts.Remove(sourceTableId);
                _tableDiscounts.Remove(targetTable.TableId);
                _approvedDiscountPercent = 0;
                nudDiscount.Value = 0;

                _selectedTableId = targetTable.TableId;
                _selectedTableName = targetTable.TableName;
                await RefreshAllAsync();
                Info($"Đã gộp chung hóa đơn vào [{_selectedTableName}] thành công!", "Gộp bàn hoàn tất");
            }
            catch (Exception ex)
            {
                ShowError("Lỗi khi gộp bàn: " + ex.Message);
            }
        }

        private void btnGenerateQR_Click(object sender, EventArgs e)
        {
            if (_selectedTableId == -1)
            {
                ShowWarning("Vui lòng chọn bàn hoặc đơn hàng cần thanh toán!");
                return;
            }
            if (FinalTotal <= 0)
            {
                ShowWarning("Bàn này chưa có món nào để tạo mã QR!");
                return;
            }

            cboPaymentMethod.SelectedItem = "Chuyển khoản QR";
            LoadQrImageSafe(picVietQR, FinalTotal, _selectedTableName);
        }

        private async void btnPrintBill_Click(object sender, EventArgs e)
        {
            if (!EnsureHasBill("Chưa có hóa đơn để in!")) return;

            Button btn = sender as Button;
            try
            {
                if (btn != null) btn.Enabled = false;
                string method = cboPaymentMethod.SelectedItem?.ToString() ?? "Tiền mặt";
                DataTable dtItems = await _netClient.GetBillDetailsByTableAsync(_selectedTableId);
                if (this.IsDisposed) return;

                string receiptContent = BuildReceiptText(dtItems, method);
                ShowReceiptPreviewDialog(receiptContent);
            }
            catch (Exception ex)
            {
                ShowError("Lỗi khi tạo phiếu in: " + ex.Message);
            }
            finally
            {
                if (btn != null && !btn.IsDisposed) btn.Enabled = true;
            }
        }

        private async void btnConfirmPayment_Click(object sender, EventArgs e)
        {
            if (!EnsureHasBill("Không có hóa đơn để thanh toán!")) return;

            string paymentMethod = cboPaymentMethod.SelectedItem?.ToString() ?? "Tiền mặt";
            decimal expectedTotal = FinalTotal;

            DialogResult confirm = MessageBox.Show(
                $"Xác nhận đã nhận đủ [{expectedTotal:N0} VNĐ] cho [{_selectedTableName}]?\n- Hình thức: {paymentMethod}\n- Bàn/Đơn sẽ tự động chuyển về trạng thái Trống.",
                "Xác nhận thanh toán",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) return;

            try
            {
                CheckoutResponseDTO res = await _netClient.CheckoutTableAsync(_selectedTableId, _selectedTableName, _approvedDiscountPercent, paymentMethod);
                if (res.IsSuccess)
                {
                    string paidTableName = _selectedTableName;
                    _tableDiscounts.Remove(_selectedTableId);
                    picVietQR.Image = null;
                    _approvedDiscountPercent = 0;
                    nudDiscount.Value = 0;
                    lblSelectedTable.Text = $"ĐÃ HOÀN TẤT: {paidTableName.ToUpper()} ({StatusEmpty})";

                    await RefreshAllAsync();
                    SmartPaymentService.PlaySuccessSound();
                    Info($"Đã thanh toán thành công {paidTableName}!\n- Số tiền: {res.FinalAmount:N0} VNĐ\n- Nguồn tiền: {paymentMethod}\n- Trạng thái: Bàn đã Trống.", "Hoàn tất");
                }
                else
                {
                    Warn("Không thể hoàn tất thanh toán. Vui lòng kiểm tra lại trạng thái hóa đơn!");
                }
            }
            catch (Exception ex)
            {
                ShowError("Lỗi khi thanh toán: " + ex.Message);
            }
        }

        private void FrmMainPOS_Load_1(object sender, EventArgs e)
        {

        }
    }
}
