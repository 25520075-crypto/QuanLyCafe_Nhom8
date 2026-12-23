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

        private readonly NetworkClient _netClient = NetworkClient.Instance;
        private List<ProductDTO> _allProducts = new List<ProductDTO>();
        private List<TableDTO> _cachedTables = new List<TableDTO>();
        private readonly Dictionary<int, int> _tableDiscounts = new Dictionary<int, int>();

        // Giỏ hàng tạm theo từng bàn khi đang ở Chế độ Offline
        private readonly Dictionary<int, List<OfflineBillItemDTO>> _offlineCarts = new Dictionary<int, List<OfflineBillItemDTO>>();
        private readonly Dictionary<int, DateTime> _offlineCheckInTimes = new Dictionary<int, DateTime>();

        private int _selectedTableId = -1;
        private string _selectedTableName = "";
        private Channel _currentChannel = Channel.DineIn;
        private decimal _currentRawTotal = 0;
        private int _approvedDiscountPercent = 0;

        private bool _isOfflineMode = false;
        private bool _isSyncingOutbox = false;

        private Panel _pnlOfflineBanner;
        private Label _lblOfflineBanner;
        private Button _btnSyncNow;

        private DateTime _lastNetErrorShownUtc = DateTime.MinValue;
        private bool _isShowingNetError = false;

        private decimal FinalTotal => _currentRawTotal - (_currentRawTotal * _approvedDiscountPercent / 100m);

        public FrmMainPOS()
        {
            InitializeComponent();
            BuildModernPosInterface();
            BuildOfflineStatusBanner();

            _netClient.Start();
            _netClient.OnServerEventReceived += OnTcpServerEventReceived;
            _netClient.OnConnectionStateChanged += OnTcpConnectionStateChanged;

            this.Shown += async (s, e) => await LoadInitialDataAsync();
        }

        private void BuildOfflineStatusBanner()
        {
            _pnlOfflineBanner = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                BackColor = Color.FromArgb(192, 57, 43),
                Visible = false,
                Padding = new Padding(12, 4, 12, 4)
            };

            _lblOfflineBanner = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "⚠ CHẾ ĐỘ OFFLINE — Đang bán hàng bằng dữ liệu lưu tạm"
            };

            _btnSyncNow = new Button
            {
                Dock = DockStyle.Right,
                Width = 165,
                Text = "🔄 Đồng bộ ngay",
                BackColor = Color.White,
                ForeColor = Color.FromArgb(192, 57, 43),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnSyncNow.FlatAppearance.BorderSize = 0;
            _btnSyncNow.Click += async (s, e) => await SyncOfflineOutboxAsync(manualTrigger: true);

            _pnlOfflineBanner.Controls.Add(_lblOfflineBanner);
            _pnlOfflineBanner.Controls.Add(_btnSyncNow);
            this.Controls.Add(_pnlOfflineBanner);
            _pnlOfflineBanner.BringToFront();
        }

        private void UpdateOfflineBannerUI(string extraStatus = null)
        {
            if (this.IsDisposed || _pnlOfflineBanner == null) return;

            int pending = OfflineOutboxService.GetPendingCount();

            if (_isOfflineMode)
            {
                _pnlOfflineBanner.BackColor = Color.FromArgb(192, 57, 43);
                _btnSyncNow.ForeColor = Color.FromArgb(192, 57, 43);
                _btnSyncNow.Enabled = false;
                _lblOfflineBanner.Text =
                    $"⚠ CHẾ ĐỘ OFFLINE (Mất kết nối CafeServer) | Hàng đợi chờ đồng bộ: {pending} đơn" +
                    (string.IsNullOrEmpty(extraStatus) ? "" : $" — {extraStatus}");
                _pnlOfflineBanner.Visible = true;
            }
            else if (pending > 0 || _isSyncingOutbox)
            {
                _pnlOfflineBanner.BackColor = Color.FromArgb(230, 126, 34);
                _btnSyncNow.ForeColor = Color.FromArgb(211, 84, 0);
                _btnSyncNow.Enabled = !_isSyncingOutbox;
                _lblOfflineBanner.Text = _isSyncingOutbox
                    ? $"🔄 Đang tự động đồng bộ {pending} hóa đơn Offline lên CafeServer..."
                    : $"🟠 Đã kết nối CafeServer — Còn {pending} hóa đơn Offline chưa đồng bộ" +
                      (string.IsNullOrEmpty(extraStatus) ? "" : $" ({extraStatus})");
                _pnlOfflineBanner.Visible = true;
            }
            else
            {
                _pnlOfflineBanner.Visible = false;
            }
        }

        private async Task LoadInitialDataAsync()
        {
            try
            {
                Task<List<ProductDTO>> productsTask = _netClient.GetActiveProductsAsync();
                Task<List<TableDTO>> tablesTask = _netClient.GetAllTablesAsync();
                await Task.WhenAll(productsTask, tablesTask);

                if (this.IsDisposed) return;

                _isOfflineMode = false;
                _allProducts = productsTask.Result;
                _cachedTables = tablesTask.Result;

                OfflineCacheService.Save(_cachedTables, _allProducts);

                BindProductList(_allProducts);
                await SwitchChannelTabAsync(Channel.DineIn, reloadFromDb: false);
                UpdateOfflineBannerUI();

                if (OfflineOutboxService.GetPendingCount() > 0)
                {
                    await SyncOfflineOutboxAsync(manualTrigger: false);
                }
            }
            catch (Exception ex)
            {
                await EnterOfflineModeAsync("Không kết nối được CafeServer lúc khởi động: " + ex.Message);
            }
        }

        private async Task EnterOfflineModeAsync(string reason = null)
        {
            if (this.IsDisposed) return;

            bool firstSwitch = !_isOfflineMode;
            _isOfflineMode = true;

            if (_allProducts.Count == 0 || _cachedTables.Count == 0)
            {
                OfflineCatalogSnapshot snap = OfflineCacheService.Load();
                if (_allProducts.Count == 0 && snap.Products != null && snap.Products.Count > 0)
                {
                    _allProducts = snap.Products;
                    BindProductList(_allProducts);
                }
                if (_cachedTables.Count == 0 && snap.Tables != null && snap.Tables.Count > 0)
                {
                    _cachedTables = snap.Tables;
                }
            }

            _approvedDiscountPercent = 0;
            nudDiscount.Value = 0;

            UpdateOfflineBannerUI();
            await LoadTablesToBoardAsync(reloadFromDb: false);
            await LoadBillForSelectedTableAsync();

            if (firstSwitch && !string.IsNullOrEmpty(reason))
            {
                ShowNetworkErrorThrottled(
                    "Mất kết nối tới CafeServer! Hệ thống đã chuyển sang CHẾ ĐỘ OFFLINE.\n" +
                    "• Bạn vẫn có thể chọn bàn, thêm món, xuất VietQR thật và thanh toán bình thường.\n" +
                    "• Hóa đơn sẽ được lưu tạm trên máy và tự đồng bộ khi Server kết nối lại.");
            }
        }

        private async Task SyncOfflineOutboxAsync(bool manualTrigger)
        {
            if (_isSyncingOutbox || _isOfflineMode || this.IsDisposed) return;

            List<OfflineBillSyncDTO> pendingList = OfflineOutboxService.LoadAll();
            if (pendingList.Count == 0)
            {
                UpdateOfflineBannerUI();
                if (manualTrigger) Info("Không có hóa đơn Offline nào đang chờ đồng bộ!");
                return;
            }

            _isSyncingOutbox = true;
            UpdateOfflineBannerUI();

            int syncedCount = 0;
            int duplicateCount = 0;
            int conflictCount = 0;
            string stopError = null;

            try
            {
                foreach (OfflineBillSyncDTO tx in pendingList)
                {
                    try
                    {
                        OfflineSyncResponseDTO resp = await _netClient.SyncOfflineTransactionAsync(tx);
                        if (resp != null)
                        {
                            OfflineOutboxService.RemoveById(tx.ClientTxId);
                            syncedCount++;
                            if (resp.IsDuplicate) duplicateCount++;
                            if (resp.HasConflict) conflictCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        stopError = ex.Message;
                        break;
                    }
                }
            }
            finally
            {
                _isSyncingOutbox = false;
            }

            if (this.IsDisposed) return;

            UpdateOfflineBannerUI(stopError);

            if (syncedCount > 0)
            {
                await RefreshAllAsync(reloadTablesFromDb: true);
                SmartPaymentService.PlaySuccessSound();

                StringBuilder msg = new StringBuilder();
                msg.AppendLine($"Đã tự động đồng bộ thành công {syncedCount} hóa đơn Offline lên CafeServer!");
                if (duplicateCount > 0) msg.AppendLine($"• Bỏ qua {duplicateCount} đơn trùng mã giao dịch (ClientTxId).");
                if (conflictCount > 0) msg.AppendLine($"• Có {conflictCount} đơn ghi nhận xung đột bàn vào AuditLogs.");
                if (!string.IsNullOrEmpty(stopError)) msg.AppendLine($"• Một số đơn còn lại chưa đồng bộ được: {stopError}");

                Info(msg.ToString(), "Đồng bộ Offline hoàn tất");
            }
            else if (manualTrigger && !string.IsNullOrEmpty(stopError))
            {
                Warn($"Chưa thể đồng bộ hàng đợi Offline lên Server:\n{stopError}\n\n" +
                     "(Các đơn vẫn được giữ nguyên trong file hàng đợi trên máy.)");
            }
        }

        private void OnTcpConnectionStateChanged(bool connected, string statusText)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;

            this.BeginInvoke(new Action(async () =>
            {
                if (this.IsDisposed) return;

                if (!connected)
                {
                    await EnterOfflineModeAsync(statusText);
                }
                else
                {
                    bool wasOffline = _isOfflineMode;
                    _isOfflineMode = false;
                    UpdateOfflineBannerUI();

                    if (wasOffline)
                    {
                        await LoadAllProductsAsync();
                        await RefreshAllAsync(reloadTablesFromDb: true);
                    }

                    await SyncOfflineOutboxAsync(manualTrigger: false);
                }
            }));
        }

        private void OnTcpServerEventReceived(MsgType msgType, string payload)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;

            this.BeginInvoke(new Action(async () =>
            {
                if (this.IsDisposed || _isOfflineMode) return;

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
            _netClient.OnConnectionStateChanged -= OnTcpConnectionStateChanged;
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
                Warn(msg);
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

        private bool IsItemSentToKitchen(DataGridViewRow row)
        {
            if (row == null) return false;

            foreach (DataGridViewCell cell in row.Cells)
            {
                if (cell.Value == null) continue;
                if (cell.Value is bool isSentBool) return isSentBool;

                string val = cell.Value.ToString().Trim().ToLowerInvariant();
                if (val.Contains("nháp") || val.Contains("chưa gửi") || val.Contains("mới gọi") || val.Contains("chờ xác nhận") || val.Contains("offline"))
                    return false;

                if (val.Contains("đã gửi") || val.Contains("chờ pha") || val.Contains("đang pha") ||
                    val.Contains("đang làm") || val.Contains("hoàn thành") || val.Contains("đã xong") ||
                    val.Contains("pha chế") || val.Contains("đã phục vụ"))
                    return true;
            }

            return false;
        }

        private DataTable BuildOfflineBillDataTable(int tableId)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("BillDetailId", typeof(int));
            dt.Columns.Add("Tên món", typeof(string));
            dt.Columns.Add("SL", typeof(int));
            dt.Columns.Add("Đơn giá", typeof(decimal));
            dt.Columns.Add("Thành tiền", typeof(decimal));
            dt.Columns.Add("Trạng thái", typeof(string));

            if (_offlineCarts.TryGetValue(tableId, out List<OfflineBillItemDTO> items))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    OfflineBillItemDTO it = items[i];
                    dt.Rows.Add(i + 1, it.ProductName, it.Quantity, it.UnitPrice, it.Quantity * it.UnitPrice, "Lưu tạm (Offline)");
                }
            }

            return dt;
        }

        // ==================== XỬ LÝ SƠ ĐỒ BÀN & THỰC ĐƠN ====================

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
                if (!_isOfflineMode && (reloadFromDb || _cachedTables.Count == 0))
                {
                    _cachedTables = await _netClient.GetAllTablesAsync();
                    OfflineCacheService.Save(_cachedTables, _allProducts);
                }
            }
            catch (Exception ex)
            {
                if (!_isOfflineMode)
                {
                    await EnterOfflineModeAsync(ex.Message);
                    return;
                }
            }

            if (this.IsDisposed) return;

            ClearAndDispose(flpTables);
            flpTables.SuspendLayout();

            foreach (TableDTO table in _cachedTables)
            {
                if (GetChannel(table.TableName) != _currentChannel) continue;

                bool hasOfflineItems = _offlineCarts.TryGetValue(table.TableId, out List<OfflineBillItemDTO> cart) && cart.Count > 0;
                string displayStatus = _isOfflineMode
                    ? (hasOfflineItems ? "Có khách (Offline)" : "Trống (Offline)")
                    : table.Status;

                bool isEmpty = _isOfflineMode ? !hasOfflineItems : (table.Status == StatusEmpty);
                bool isSelected = table.TableId == _selectedTableId;
                string title = isSelected
                    ? $"✔ {table.TableName}\n({displayStatus})"
                    : $"{table.TableName}\n({displayStatus})";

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

        private void LoadAllProducts()
        {
            _ = LoadAllProductsAsync();
        }

        private async Task LoadAllProductsAsync()
        {
            if (_isOfflineMode) return;

            try
            {
                List<ProductDTO> products = await _netClient.GetActiveProductsAsync();
                if (this.IsDisposed) return;

                _allProducts = products;
                OfflineCacheService.Save(_cachedTables, _allProducts);
                BindProductList(_allProducts);
            }
            catch (Exception ex)
            {
                await EnterOfflineModeAsync(ex.Message);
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

                _approvedDiscountPercent = (!_isOfflineMode && _tableDiscounts.TryGetValue(_selectedTableId, out int savedDiscount))
                    ? savedDiscount : 0;
                nudDiscount.Value = _approvedDiscountPercent;

                string statusLabel = _isOfflineMode ? "OFFLINE" : table.Status;
                lblSelectedTable.Text = $"ĐANG PHỤC VỤ: {_selectedTableName.ToUpper()} ({statusLabel})";
                ReplaceQrImage(null);

                await LoadTablesToBoardAsync(reloadFromDb: false);
                await LoadBillForSelectedTableAsync();
            }
        }

        private async Task LoadBillForSelectedTableAsync()
        {
            int targetTableId = _selectedTableId;
            if (targetTableId == -1) return;

            DataTable dt;
            if (_isOfflineMode)
            {
                dt = BuildOfflineBillDataTable(targetTableId);
            }
            else
            {
                try
                {
                    dt = await _netClient.GetBillDetailsByTableAsync(targetTableId);
                }
                catch (Exception ex)
                {
                    await EnterOfflineModeAsync(ex.Message);
                    return;
                }
            }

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

        private void UpdateTotalDisplay()
        {
            string modeSuffix = _isOfflineMode ? " [OFFLINE]" : "";
            lblTotalAmount.Text = _approvedDiscountPercent > 0
                ? $"TỔNG THANH TOÁN (Giảm {_approvedDiscountPercent}%): {FinalTotal:N0} VNĐ{modeSuffix}"
                : $"TỔNG THANH TOÁN: {FinalTotal:N0} VNĐ{modeSuffix}";
        }

        private void ReplaceQrImage(Image newImage)
        {
            Image old = picVietQR.Image;
            picVietQR.Image = newImage;
            if (old != null && !ReferenceEquals(old, newImage))
            {
                old.Dispose();
            }
        }

        // ==================== SỰ KIỆN NGHIỆP VỤ POS (ONLINE & OFFLINE-FIRST) ====================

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

            int productId = Convert.ToInt32(cboProducts.SelectedValue);
            int quantity = Convert.ToInt32(nudQuantity.Value);

            if (_isOfflineMode)
            {
                AddItemOffline(productId, quantity);
                await RefreshAllAsync(reloadTablesFromDb: false);
                return;
            }

            Button btn = sender as Button;
            try
            {
                if (btn != null) btn.Enabled = false;
                await _netClient.AddItemToTableAsync(_selectedTableId, productId, quantity);
                await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                await EnterOfflineModeAsync(ex.Message);
                AddItemOffline(productId, quantity);
                await RefreshAllAsync(reloadTablesFromDb: false);
            }
            finally
            {
                if (btn != null && !btn.IsDisposed) btn.Enabled = true;
            }
        }

        private void AddItemOffline(int productId, int quantity)
        {
            ProductDTO prod = cboProducts.SelectedItem as ProductDTO
                ?? _allProducts.FirstOrDefault(p => p.ProductId == productId);
            if (prod == null) return;

            if (!_offlineCarts.TryGetValue(_selectedTableId, out List<OfflineBillItemDTO> cart))
            {
                cart = new List<OfflineBillItemDTO>();
                _offlineCarts[_selectedTableId] = cart;
                _offlineCheckInTimes[_selectedTableId] = DateTime.UtcNow;
            }

            OfflineBillItemDTO existing = cart.FirstOrDefault(x => x.ProductId == prod.ProductId);
            if (existing != null)
            {
                existing.Quantity += quantity;
            }
            else
            {
                cart.Add(new OfflineBillItemDTO
                {
                    ProductId = prod.ProductId,
                    ProductName = prod.ProductName,
                    Quantity = quantity,
                    UnitPrice = prod.Price,
                    Note = ""
                });
            }
        }

        private async void btnSendKitchen_Click(object sender, EventArgs e)
        {
            if (_isOfflineMode)
            {
                Warn("Đang ở Chế độ Offline (mất kết nối CafeServer). Không thể đẩy đơn realtime xuống Quầy Pha Chế!");
                return;
            }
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

            if (_isOfflineMode)
            {
                if (_offlineCarts.TryGetValue(_selectedTableId, out List<OfflineBillItemDTO> cart))
                {
                    int idx = billDetailId - 1;
                    if (idx >= 0 && idx < cart.Count)
                    {
                        cart.RemoveAt(idx);
                        if (cart.Count == 0)
                        {
                            _offlineCarts.Remove(_selectedTableId);
                            _offlineCheckInTimes.Remove(_selectedTableId);
                        }
                    }
                }
                await RefreshAllAsync(reloadTablesFromDb: false);
                return;
            }

            string itemName = dgvBillDetails.CurrentRow.Cells["Tên món"].Value.ToString();
            bool isSentToKitchen = IsItemSentToKitchen(dgvBillDetails.CurrentRow);
            string managerName = "";

            if (isSentToKitchen)
            {
                ManagerVerifyResponseDTO approval = await RequestManagerApprovalDialogAsync(
                    $"Hủy món ĐÃ GỬI PHA CHẾ [{itemName}] tại {_selectedTableName}");
                if (!approval.IsApproved) return;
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
            if (_isOfflineMode)
            {
                nudDiscount.Value = 0;
                Warn("Đang ở Chế độ Offline — tạm khóa giảm giá yêu cầu duyệt Quản lý từ xa!");
                return;
            }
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
            if (_isOfflineMode)
            {
                Warn("Đang ở Chế độ Offline — tạm khóa Chuyển bàn để tránh xung đột dữ liệu giữa các máy POS!");
                return;
            }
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
            if (_isOfflineMode)
            {
                Warn("Đang ở Chế độ Offline — tạm khóa Gộp bàn để tránh xung đột dữ liệu giữa các máy POS!");
                return;
            }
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

        private async void btnGenerateQR_Click(object sender, EventArgs e)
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

            if (_isOfflineMode)
            {
                decimal amount = FinalTotal;
                string tableName = _selectedTableName;
                Bitmap bmp = await Task.Run(() => SmartPaymentService.GetQrBitmap(amount, tableName));
                if (!this.IsDisposed) ReplaceQrImage(bmp);
                return;
            }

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
                DataTable dtItems = _isOfflineMode
                    ? BuildOfflineBillDataTable(_selectedTableId)
                    : await _netClient.GetBillDetailsByTableAsync(_selectedTableId);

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

            if (_isOfflineMode)
            {
                await CheckoutOfflineAsync(paymentMethod, expectedTotal);
                return;
            }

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
                    ReplaceQrImage(null);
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

        private async Task CheckoutOfflineAsync(string paymentMethod, decimal expectedTotal)
        {
            DialogResult confirm = MessageBox.Show(
                $"[CHẾ ĐỘ OFFLINE]\nXác nhận đã thu đủ [{expectedTotal:N0} VNĐ] cho [{_selectedTableName}]?\n" +
                $"• Hình thức: {paymentMethod}\n" +
                $"• Hóa đơn sẽ được lưu tạm vào hàng đợi cục bộ và tự động đồng bộ khi CafeServer kết nối lại.",
                "Thanh toán Offline",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) return;

            if (!_offlineCarts.TryGetValue(_selectedTableId, out List<OfflineBillItemDTO> items) || items.Count == 0)
            {
                Warn("Không tìm thấy món trong giỏ Offline!");
                return;
            }

            OfflineBillSyncDTO tx = new OfflineBillSyncDTO
            {
                ClientTxId = Guid.NewGuid(),
                TableId = _selectedTableId,
                TableName = _selectedTableName,
                CheckInTimeUtc = _offlineCheckInTimes.TryGetValue(_selectedTableId, out DateTime checkIn) ? checkIn : DateTime.UtcNow,
                CheckOutTimeUtc = DateTime.UtcNow,
                DiscountPercent = 0,
                PaymentMethod = paymentMethod,
                FinalAmount = expectedTotal,
                StaffUsername = Environment.UserName,
                Items = items.Select(i => new OfflineBillItemDTO
                {
                    ProductId = i.ProductId,
                    ProductName = i.ProductName,
                    Quantity = i.Quantity,
                    UnitPrice = i.UnitPrice,
                    Note = i.Note
                }).ToList()
            };

            OfflineOutboxService.Enqueue(tx);

            string paidTableName = _selectedTableName;
            _offlineCarts.Remove(_selectedTableId);
            _offlineCheckInTimes.Remove(_selectedTableId);
            ReplaceQrImage(null);
            lblSelectedTable.Text = $"ĐÃ LƯU OFFLINE: {paidTableName.ToUpper()} (Chờ đồng bộ)";

            UpdateOfflineBannerUI();
            await RefreshAllAsync(reloadTablesFromDb: false);
            SmartPaymentService.PlaySuccessSound();

            Info($"Đã lưu hóa đơn Offline cho [{paidTableName}] thành công!\n" +
                 $"• Mã giao dịch (ClientTxId): {tx.ClientTxId}\n" +
                 $"• Số tiền: {tx.FinalAmount:N0} VNĐ ({paymentMethod})\n" +
                 $"• Hàng đợi hiện có: {OfflineOutboxService.GetPendingCount()} đơn chờ đồng bộ.",
                 "Thanh toán Offline hoàn tất");
        }

        private void FrmMainPOS_Load_1(object sender, EventArgs e)
        {

        }
    }
}
