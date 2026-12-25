using Protocol;
using QuanLyCafe_Nhom8.Services;
using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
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

        private readonly string _staffUsername;
        private OfflineOutboxService _orders;
        private int _billVersion;
        private bool _paymentInProgress;
        private readonly HashSet<int> _unconfirmedTables = new HashSet<int>();
        private TableDTO SelectedTable => _cachedTables.FirstOrDefault(t => t.TableId == _selectedTableId);
        private OfflineBillSyncDTO SelectedDraft => _orders?.FindDraft(_selectedTableId);
        // Giỏ chưa thu tiền vẫn phục vụ tại máy này, kể cả khi TCP đã nối lại.
        private bool UsesLocalBill => _isOfflineMode || SelectedDraft != null;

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

        public FrmMainPOS(string staffUsername)
        {
            _staffUsername = staffUsername;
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
            _btnSyncNow.Click += async (s, e) =>
            {
                if (_isSyncingOutbox || !LoadOfflineOrders()) return;
                ClearDisplayedBill();
                if (!_isOfflineMode && _allProducts.Count == 0) await LoadAllProductsAsync();
                await RefreshAllAsync();
                if (_orders.Pending.Count > 0) await SyncOfflineOutboxAsync(manualTrigger: true);
            };

            _pnlOfflineBanner.Controls.Add(_lblOfflineBanner);
            _pnlOfflineBanner.Controls.Add(_btnSyncNow);
            this.Controls.Add(_pnlOfflineBanner);
            _pnlOfflineBanner.BringToFront();
        }

        private bool LoadOfflineOrders()
        {
            try
            {
                _orders = new OfflineOutboxService(OfflineCacheService.StorageDirectory);
                UpdateOfflineBannerUI();
                return true;
            }
            catch (Exception ex)
            {
                UpdateOfflineBannerUI("Không thể đọc tệp ngoại tuyến");
                ShowError("Không đọc được dữ liệu ngoại tuyến. Giữ nguyên tệp để kiểm tra.\n" + ex.Message);
                return false;
            }
        }

        private void UpdateOfflineBannerUI(string extraStatus = null)
        {
            if (IsDisposed) return;
            int pending = _orders?.Pending.Count ?? 0;
            int drafts = _orders?.Drafts.Count ?? 0;
            bool error = _orders == null || !string.IsNullOrEmpty(extraStatus);
            _pnlOfflineBanner.Visible = error || _isOfflineMode || pending > 0 || drafts > 0 || _isSyncingOutbox;
            _pnlOfflineBanner.BackColor = error || _isOfflineMode ? Theme.Red : Theme.SlateBtn;
            _btnSyncNow.Text = _isOfflineMode || pending == 0 ? "Tải lại dữ liệu" : "Đồng bộ ngay";
            _btnSyncNow.Enabled = !_isSyncingOutbox;
            string mode = _isOfflineMode ? "OFFLINE" : _isSyncingOutbox ? "Đang đồng bộ" : "Đã kết nối";
            string counts = _orders == null ? "Tạm khóa bán ngoại tuyến"
                : $"{drafts} giỏ trên máy chưa thu tiền  |  {pending} hóa đơn chờ đồng bộ";
            _lblOfflineBanner.Text = $"{mode}  |  {counts}" +
                (string.IsNullOrEmpty(extraStatus) ? "" : $"  |  {extraStatus}");
        }

        private async Task HandleReadErrorAsync(Exception ex)
        {
            if (IsDisposed) return;
            if (ex is IOException && !_netClient.IsConnected)
                await EnterOfflineModeAsync(ex.Message);
            else
            {
                UpdateOfflineBannerUI("Không tải được dữ liệu từ máy chủ. Hãy thử lại.");
                ShowNetworkErrorThrottled("Chưa tải được dữ liệu từ máy chủ. " + ex.Message);
            }
        }

        private async Task LoadInitialDataAsync()
        {
            LoadOfflineOrders();
            try
            {
                Task<List<ProductDTO>> productsTask = _netClient.GetActiveProductsAsync();
                Task<List<TableDTO>> tablesTask = _netClient.GetAllTablesAsync();
                await Task.WhenAll(productsTask, tablesTask);

                if (IsDisposed || !_netClient.IsConnected) return;

                _isOfflineMode = false;
                _allProducts = productsTask.Result;
                _cachedTables = tablesTask.Result;

                OfflineCacheService.Save(_cachedTables, _allProducts);

                BindProductList(_allProducts);
                await SwitchChannelTabAsync(Channel.DineIn, reloadFromDb: false);
                UpdateOfflineBannerUI();

                await SyncOfflineOutboxAsync(manualTrigger: false);
            }
            catch (Exception ex)
            {
                await HandleReadErrorAsync(ex);
            }
        }

        private async Task EnterOfflineModeAsync(string reason = null)
        {
            if (IsDisposed || _isOfflineMode || _netClient.IsConnected) return;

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

            ClearDisplayedBill();
            UpdateOfflineBannerUI();
            await LoadTablesToBoardAsync(reloadFromDb: false);
            await LoadBillForSelectedTableAsync();

            if (!string.IsNullOrEmpty(reason) && _orders != null)
            {
                ShowNetworkErrorThrottled(
                    "Mất kết nối tới CafeServer! Hệ thống đã chuyển sang CHẾ ĐỘ OFFLINE.\n" +
                    "• Chỉ mở đơn mới ở bàn trống theo dữ liệu gần nhất. Giỏ trên máy được lưu sau mỗi thay đổi.\n" +
                    "• Hóa đơn đã thu tiền sẽ chờ máy chủ xác nhận khi có mạng lại.");
            }
        }

        private async Task SyncOfflineOutboxAsync(bool manualTrigger)
        {
            if (_isSyncingOutbox || _isOfflineMode || IsDisposed || _orders == null || !_netClient.IsConnected) return;

            if (_orders.Pending.Count == 0) return;

            _isSyncingOutbox = true;
            UpdateOfflineBannerUI();

            int syncedCount = 0;
            int duplicateCount = 0;
            int conflictCount = 0;
            string stopError = null;

            try
            {
                while (!IsDisposed && !_isOfflineMode && _orders.Pending.Count > 0)
                {
                    var tx = _orders.Pending[0];
                    try
                    {
                        OfflineSyncResponseDTO resp = await _netClient.SyncOfflineTransactionAsync(tx);
                        if (IsDisposed) return;
                        _orders.Acknowledge(tx.ClientTxId, resp);
                        syncedCount++;
                        if (resp.IsDuplicate) duplicateCount++;
                        if (resp.HasConflict) conflictCount++;
                    }
                    catch (Exception ex)
                    {
                        stopError = ex is ServerRequestException server && server.ErrorCode == "UNKNOWN_MSG"
                            ? "Máy chủ chưa hỗ trợ đồng bộ ngoại tuyến. Hóa đơn vẫn được giữ trên máy."
                            : ex.Message;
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
                if (conflictCount > 0) msg.AppendLine($"• Máy chủ báo {conflictCount} đơn có xung đột bàn. Vui lòng đối soát.");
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
                if (IsDisposed || connected != _netClient.IsConnected) return;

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
                        if (SelectedDraft == null) ClearDisplayedBill();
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
            if (IsDisposed) return;
            await LoadTablesToBoardAsync(reloadTablesFromDb);
            if (IsDisposed) return;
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

        private void ClearDisplayedBill()
        {
            ++_billVersion;
            dgvBillDetails.DataSource = null;
            _currentRawTotal = 0;
            _approvedDiscountPercent = 0;
            nudDiscount.Value = 0;
            ReplaceQrImage(null);
            UpdateTotalDisplay();
        }

        private string DisplayStatus(TableDTO table)
        {
            if (_orders?.FindDraft(table.TableId) != null)
                return table.Status == "Có khách" ? "Giỏ riêng + đơn máy chủ" : "Giỏ trên máy";
            if (!_isOfflineMode) return table.Status;
            if (_unconfirmedTables.Contains(table.TableId)) return "Chờ kiểm tra";
            return table.Status == StatusEmpty ? "Trống (lần cuối)" : "Đơn máy chủ";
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
            dt.Columns.Add("Ghi chú", typeof(string));

            var items = _orders?.FindDraft(tableId)?.Items;
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    OfflineBillItemDTO it = items[i];
                    dt.Rows.Add(i + 1, it.ProductName, it.Quantity, it.UnitPrice, it.Quantity * it.UnitPrice, "Lưu tạm (Offline)", it.Note ?? "");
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
            if (_currentChannel != channel)
            {
                txtNote.Clear();
                _selectedTableId = -1;
                _selectedTableName = "";
                lblSelectedTable.Text = "CHƯA CHỌN BÀN / ĐƠN";
                ClearDisplayedBill();
            }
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
                    var tables = await _netClient.GetAllTablesAsync();
                    if (IsDisposed || _isOfflineMode) return;
                    _cachedTables = tables;
                    _unconfirmedTables.Clear();
                    OfflineCacheService.Save(_cachedTables, _allProducts);
                }
            }
            catch (Exception ex)
            {
                await HandleReadErrorAsync(ex);
                if (_isOfflineMode) return;
            }
            if (this.IsDisposed) return;

            ClearAndDispose(flpTables);
            flpTables.SuspendLayout();

            // Vẫn có thể thu tiền giỏ cũ nếu bàn không còn trong danh mục mới.
            var tablesToShow = _cachedTables.ToList();
            if (_orders != null)
            {
                foreach (var draft in _orders.Drafts)
                    if (!tablesToShow.Any(t => t.TableId == draft.TableId))
                        tablesToShow.Add(new TableDTO { TableId = draft.TableId, TableName = draft.TableName });
            }

            foreach (TableDTO table in tablesToShow)
            {
                if (GetChannel(table.TableName) != _currentChannel) continue;

                bool hasDraft = _orders?.FindDraft(table.TableId) != null;
                bool blocked = _isOfflineMode && !hasDraft &&
                    (_orders == null || table.Status != StatusEmpty || _unconfirmedTables.Contains(table.TableId));
                string displayStatus = DisplayStatus(table);
                bool isEmpty = !hasDraft && table.Status == StatusEmpty;
                bool isSelected = table.TableId == _selectedTableId;
                string title = isSelected
                    ? $"✔ {table.TableName}\n({displayStatus})"
                    : $"{table.TableName}\n({displayStatus})";

                Button btn = MakeButton(
                    title,
                    Point.Empty,
                    new Size(128, 96),
                    blocked ? Theme.SlateBtn : hasDraft ? Theme.Blue : isEmpty ? Theme.Green : Theme.Orange,
                    TableButton_Click);
                btn.Enabled = !blocked;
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
                if (IsDisposed || _isOfflineMode) return;

                _allProducts = products;
                OfflineCacheService.Save(_cachedTables, _allProducts);
                BindProductList(_allProducts);
            }
            catch (Exception ex)
            {
                await HandleReadErrorAsync(ex);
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
                if (_selectedTableId != table.TableId) txtNote.Clear();
                _selectedTableId = table.TableId;
                _selectedTableName = table.TableName;

                ClearDisplayedBill();
                lblSelectedTable.Text = $"{_selectedTableName.ToUpper()} ({DisplayStatus(table)})";
                await LoadTablesToBoardAsync(reloadFromDb: false);
                await LoadBillForSelectedTableAsync();
            }
        }

        private async Task LoadBillForSelectedTableAsync()
        {
            int targetTableId = _selectedTableId;
            if (targetTableId == -1) return;

            int version = ++_billVersion;
            bool local = UsesLocalBill;
            DataTable dt;
            if (local)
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
                    if (IsDisposed || version != _billVersion) return;
                    ClearDisplayedBill();
                    await HandleReadErrorAsync(ex);
                    return;
                }
            }

            if (IsDisposed || version != _billVersion || targetTableId != _selectedTableId || local != UsesLocalBill) return;
            var table = SelectedTable;
            string status = table == null ? "Giỏ trên máy" : DisplayStatus(table);
            lblSelectedTable.Text = $"{_selectedTableName.ToUpper()} ({status})";
            decimal oldTotal = FinalTotal;
            dgvBillDetails.DataSource = dt;
            if (dgvBillDetails.Columns["Ghi chú"] != null)
            {
                var column = dgvBillDetails.Columns["Ghi chú"];
                column.DefaultCellStyle.ForeColor = Theme.Red;
                column.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                dgvBillDetails.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            }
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

            if (!local && _currentRawTotal <= 0) _tableDiscounts.Remove(targetTableId);
            _approvedDiscountPercent = !local && _tableDiscounts.TryGetValue(targetTableId, out int discount)
                ? discount : 0;
            nudDiscount.Value = _approvedDiscountPercent;
            if (FinalTotal != oldTotal) ReplaceQrImage(null);
            UpdateTotalDisplay();
        }

        private void UpdateTotalDisplay()
        {
            string modeSuffix = UsesLocalBill ? " [OFFLINE]" : "";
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
            string note = txtNote.Text.Trim();

            int tableId = _selectedTableId;
            if (UsesLocalBill)
            {
                var table = SelectedTable;
                if (table == null || _unconfirmedTables.Contains(tableId))
                {
                    Warn("Chưa xác định được trạng thái bàn. Hãy kiểm tra lại khi có kết nối.");
                    return;
                }
                if (SelectedDraft == null && table.Status != StatusEmpty)
                {
                    Warn("Bàn có đơn trên máy chủ. Hãy chọn một bàn trống để bán ngoại tuyến.");
                    return;
                }
                var product = _allProducts.FirstOrDefault(p => p.ProductId == productId);
                if (product == null) return;
                await EditLocalBillAsync(() =>
                {
                    _orders.AddItem(table, product, quantity, _staffUsername, note);
                    txtNote.Clear();
                });
                return;
            }

            Button btn = sender as Button;
            try
            {
                if (btn != null) btn.Enabled = false;
                _unconfirmedTables.Add(tableId);
                await _netClient.AddItemToTableAsync(tableId, productId, quantity, note);
                if (IsDisposed) return;
                if (_selectedTableId == tableId && txtNote.Text.Trim() == note) txtNote.Clear();
                // Tránh mở giỏ mới nếu mất kết nối ngay sau khi thêm món thành công.
                var table = _cachedTables.FirstOrDefault(t => t.TableId == tableId);
                if (table != null) table.Status = "Có khách";
                _unconfirmedTables.Remove(tableId);
            }
            catch (ServerRequestException ex)
            {
                _unconfirmedTables.Remove(tableId);
                Warn(ex.Message);
                return;
            }
            catch (Exception ex)
            {
                // Server có thể đã ghi món trước khi rớt mạng. Không tự phát lại lệnh.
                if (IsDisposed) return;
                _unconfirmedTables.Add(tableId);
                if (ex is IOException && !_netClient.IsConnected) await EnterOfflineModeAsync(ex.Message);
                if (!IsDisposed && _netClient.IsConnected) await RefreshAllAsync();
                if (!IsDisposed)
                    Warn($"Chưa xác nhận được thao tác thêm món. Kiểm tra đơn trước khi thêm lại.\n{ex.Message}");
                return;
            }
            finally
            {
                if (btn != null && !btn.IsDisposed) btn.Enabled = true;
            }
            await RefreshAllAsync();
        }

        private async Task EditLocalBillAsync(Action edit)
        {
            if (_orders == null)
            {
                Warn("Chưa đọc được dữ liệu ngoại tuyến. Hãy tải lại trước khi thao tác.");
                return;
            }
            try
            {
                edit();
            }
            catch (Exception ex)
            {
                UpdateOfflineBannerUI("Chưa lưu được giỏ. Hãy tải lại dữ liệu.");
                ShowError("Không thể cập nhật giỏ trên máy.\n" + ex.Message);
                return;
            }

            ClearDisplayedBill();
            UpdateOfflineBannerUI();
            await RefreshAllAsync(reloadTablesFromDb: false);
        }

        private async void btnSendKitchen_Click(object sender, EventArgs e)
        {
            if (UsesLocalBill)
            {
                Warn("Giỏ trên máy chưa gửi được xuống quầy pha chế. Vui lòng báo trực tiếp cho quầy.");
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

            if (UsesLocalBill)
            {
                if (SelectedDraft != null)
                    await EditLocalBillAsync(() => _orders.RemoveItem(_selectedTableId, billDetailId - 1));
                return;
            }

            int tableId = _selectedTableId;
            string itemName = dgvBillDetails.CurrentRow.Cells["Tên món"].Value.ToString();
            bool isSentToKitchen = IsItemSentToKitchen(dgvBillDetails.CurrentRow);
            string managerName = "";

            if (isSentToKitchen)
            {
                ManagerVerifyResponseDTO approval = await RequestManagerApprovalDialogAsync(
                    $"Hủy món ĐÃ GỬI PHA CHẾ [{itemName}] tại {_selectedTableName}");
                if (!approval.IsApproved || UsesLocalBill || tableId != _selectedTableId) return;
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
            if (UsesLocalBill)
            {
                nudDiscount.Value = 0;
                Warn("Không thể áp dụng giảm giá cho giỏ ngoại tuyến.");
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

            int tableId = _selectedTableId;
            ManagerVerifyResponseDTO approval = await RequestManagerApprovalDialogAsync(
                $"Giảm giá {requestedDiscount}% cho {_selectedTableName}");
            if (UsesLocalBill || tableId != _selectedTableId) return;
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
            if (UsesLocalBill)
            {
                Warn("Không thể chuyển bàn cho giỏ ngoại tuyến.");
                return;
            }
            if (!EnsureHasBill("Vui lòng chọn bàn đang có khách cần chuyển đi!")) return;

            TableDTO targetTable = ShowVisualTableSelectorDialog(isMoveToEmptyMode: true);
            if (targetTable == null || UsesLocalBill || _orders?.FindDraft(targetTable.TableId) != null) return;

            try
            {
                int oldTableId = _selectedTableId;
                await _netClient.MoveToEmptyTableAsync(oldTableId, targetTable.TableId);

                if (_tableDiscounts.TryGetValue(oldTableId, out int discount))
                {
                    _tableDiscounts.Remove(oldTableId);
                    _tableDiscounts[targetTable.TableId] = discount;
                }

                txtNote.Clear();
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
            if (UsesLocalBill)
            {
                Warn("Không thể gộp bàn cho giỏ ngoại tuyến.");
                return;
            }
            if (!EnsureHasBill("Vui lòng chọn bàn đang có khách cần gộp!")) return;

            TableDTO targetTable = ShowVisualTableSelectorDialog(isMoveToEmptyMode: false);
            if (targetTable == null || UsesLocalBill || _orders?.FindDraft(targetTable.TableId) != null) return;

            try
            {
                int sourceTableId = _selectedTableId;
                await _netClient.MergeOccupiedTablesAsync(sourceTableId, targetTable.TableId);

                _tableDiscounts.Remove(sourceTableId);
                _tableDiscounts.Remove(targetTable.TableId);
                _approvedDiscountPercent = 0;
                nudDiscount.Value = 0;

                txtNote.Clear();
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
                int version = _billVersion;
                DataTable dtItems = UsesLocalBill
                    ? BuildOfflineBillDataTable(_selectedTableId)
                    : await _netClient.GetBillDetailsByTableAsync(_selectedTableId);

                if (IsDisposed || version != _billVersion) return;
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
            if (_paymentInProgress || !EnsureHasBill("Không có hóa đơn để thanh toán!")) return;
            _paymentInProgress = true;
            try
            {
                string method = cboPaymentMethod.SelectedItem?.ToString() ?? "Tiền mặt";
                decimal total = FinalTotal;
                int tableId = _selectedTableId;
                string tableName = _selectedTableName;
                if (UsesLocalBill)
                {
                    await CheckoutOfflineAsync(method, total);
                    return;
                }

                int version = _billVersion;
                var confirm = MessageBox.Show(
                    $"Xác nhận đã nhận đủ [{total:N0} VNĐ] cho [{tableName}]?\nHình thức: {method}",
                    "Xác nhận thanh toán", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (confirm != DialogResult.Yes || IsDisposed) return;
                if (UsesLocalBill || version != _billVersion || tableId != _selectedTableId || total != FinalTotal)
                {
                    Warn("Dữ liệu đã thay đổi. Vui lòng kiểm tra lại hóa đơn trước khi thu tiền.");
                    return;
                }

                var res = await _netClient.CheckoutTableAsync(tableId, tableName, _approvedDiscountPercent, method);
                if (IsDisposed) return;
                if (!res.IsSuccess)
                {
                    Warn("Không thể hoàn tất thanh toán. Vui lòng kiểm tra lại trạng thái hóa đơn!");
                    return;
                }
                _tableDiscounts.Remove(tableId);
                if (tableId == _selectedTableId && !UsesLocalBill) ClearDisplayedBill();
                await RefreshAllAsync();
                SmartPaymentService.PlaySuccessSound();
                Info($"Đã thanh toán {tableName}.\nSố tiền: {res.FinalAmount:N0} VNĐ\nHình thức: {method}", "Hoàn tất");
            }
            catch (Exception ex)
            {
                ShowError("Hãy kiểm tra lại trạng thái hóa đơn trước khi thu tiền lần nữa.\n" + ex.Message);
            }
            finally
            {
                _paymentInProgress = false;
            }
        }

        private async Task CheckoutOfflineAsync(string method, decimal expectedTotal)
        {
            var draft = SelectedDraft;
            if (draft == null) return;
            bool hasServerBill = SelectedTable?.Status != StatusEmpty;
            string warning = hasServerBill
                ? "\nBàn này có thể có đơn khác trên máy chủ. Chỉ thu tiền giỏ trên máy, không gộp hai đơn."
                : "";
            var confirm = MessageBox.Show(
                $"Đã thu đủ {expectedTotal:N0} VNĐ cho giỏ trên máy [{draft.TableName}] bằng {method}?\n" +
                "Hóa đơn sẽ vào hàng đợi đến khi máy chủ xác nhận." + warning,
                "Thanh toán giỏ ngoại tuyến", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes || IsDisposed) return;
            if (SelectedDraft?.ClientTxId != draft.ClientTxId || FinalTotal != expectedTotal ||
                (!hasServerBill && SelectedTable?.Status != StatusEmpty))
            {
                Warn("Thông tin bàn hoặc giỏ đã thay đổi. Vui lòng kiểm tra lại trước khi xác nhận.");
                return;
            }

            OfflineBillSyncDTO tx;
            try
            {
                tx = _orders.Checkout(draft.ClientTxId, _staffUsername, method, expectedTotal);
            }
            catch (Exception ex)
            {
                UpdateOfflineBannerUI("Lỗi lưu hóa đơn. Hãy kiểm tra trước khi thử lại.");
                ShowError("Chưa thể lưu hóa đơn. Không thu thêm tiền. Kiểm tra giỏ và hàng đợi.\n" + ex.Message);
                return;
            }

            ClearDisplayedBill();
            UpdateOfflineBannerUI();
            SmartPaymentService.PlaySuccessSound();
            await RefreshAllAsync(reloadTablesFromDb: false);
            if (IsDisposed) return;
            if (!_isOfflineMode && !_isSyncingOutbox)
                await SyncOfflineOutboxAsync(manualTrigger: false);

            if (!IsDisposed && _orders.Pending.Any(x => x.ClientTxId == tx.ClientTxId))
                Info($"Đã lưu hóa đơn [{tx.TableName}] trên máy, chờ đồng bộ.\n" +
                     $"Mã giao dịch: {tx.ClientTxId}\nSố tiền: {tx.FinalAmount:N0} VNĐ ({method})",
                     "Đã lưu trên máy");
        }

        private void FrmMainPOS_Load_1(object sender, EventArgs e)
        {

        }
    }
}
