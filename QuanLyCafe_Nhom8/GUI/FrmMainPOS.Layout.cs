using Protocol;
using QuanLyCafe_Nhom8.Services;
using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Printing;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace QuanLyCafe_Nhom8.GUI
{
    public partial class FrmMainPOS
    {
        // Bảng màu tối giản theo phong cách phần mềm POS thực tế (tông Nâu Espresso + Trung tính)
        private static class Theme
        {
            public static readonly Color BgMain = Color.FromArgb(243, 241, 238);       // Nền xám kem dịu mắt
            public static readonly Color BgBoard = Color.FromArgb(249, 248, 246);      // Nền khu vực sơ đồ bàn
            public static readonly Color BgGrid = Color.White;
            public static readonly Color BorderSubtle = Color.FromArgb(224, 220, 215); // Viền mảnh tinh tế

            public static readonly Color Brown = Color.FromArgb(92, 61, 46);           // Nâu cà phê ấm (sáng hơn hẳn)
            public static readonly Color HeaderBtn = Color.FromArgb(118, 82, 64);      // Nút Header nâu sáng đồng bộ
            public static readonly Color BrownLight = Color.FromArgb(138, 98, 78);     // Nút phụ nâu nhạt
            public static readonly Color CreamText = Color.FromArgb(255, 244, 230);    // Chữ kem sáng dễ đọc
            public static readonly Color SlateBtn = Color.FromArgb(71, 85, 105);       // Nút thao tác phụ
            public static readonly Color TabIdle = Color.FromArgb(232, 227, 222);

            // Màu trạng thái trầm, không chói
            public static readonly Color Green = Color.FromArgb(27, 127, 70);          // Bàn trống / Thêm món
            public static readonly Color GreenBright = Color.FromArgb(34, 153, 84);
            public static readonly Color GreenDark = Color.FromArgb(20, 90, 50);
            public static readonly Color Orange = Color.FromArgb(194, 87, 26);         // Bàn có khách / Thanh toán
            public static readonly Color Blue = Color.FromArgb(37, 99, 150);           // Gửi pha chế / VietQR
            public static readonly Color Purple = Color.FromArgb(92, 68, 60);          // Gộp bàn (đồng bộ tông nâu)
            public static readonly Color Red = Color.FromArgb(176, 48, 42);            // Hủy món / Cảnh báo

            public static readonly Font Brand = new Font("Segoe UI", 12.5f, FontStyle.Bold);
            public static readonly Font Total = new Font("Segoe UI", 13f, FontStyle.Bold);
            public static readonly Font Header = new Font("Segoe UI", 11.5f, FontStyle.Bold);
            public static readonly Font SubHeader = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            public static readonly Font Bold10 = new Font("Segoe UI", 10f, FontStyle.Bold);
            public static readonly Font Bold95 = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            public static readonly Font Bold9 = new Font("Segoe UI", 9f, FontStyle.Bold);
            public static readonly Font Regular10 = new Font("Segoe UI", 10f, FontStyle.Regular);
            public static readonly Font Regular95 = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            public static readonly Font Italic85 = new Font("Segoe UI", 8.5f, FontStyle.Italic);
            public static readonly Font Receipt = new Font("Consolas", 9.5f, FontStyle.Regular);
        }

        // Các điều khiển giao diện cần truy cập từ phần xử lý sự kiện
        private Dictionary<Channel, Button> _mainTabButtons;
        private FlowLayoutPanel flpTables;
        private TextBox txtSearchProduct;
        private TextBox txtNote;
        private ComboBox cboProducts;
        private ComboBox cboPaymentMethod;
        private NumericUpDown nudQuantity;
        private NumericUpDown nudDiscount;
        private DataGridView dgvBillDetails;
        private Label lblSelectedTable;
        private Label lblTotalAmount;
        private PictureBox picVietQR;
        private FrmKDS _kdsForm;

        // ==================== CÁC HÀM TIỆN ÍCH GIAO DIỆN ====================

        private static Panel MakeCardPanel(Point loc, Size size)
        {
            Panel pnl = new Panel { Location = loc, Size = size, BackColor = Color.White };
            pnl.Paint += (s, e) =>
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1))
                {
                    e.Graphics.DrawRectangle(p, 0, 0, pnl.Width - 1, pnl.Height - 1);
                }
            };
            return pnl;
        }

        private static Button MakeButton(string text, Point loc, Size size, Color back, EventHandler onClick = null, Font font = null)
        {
            var btn = new Button
            {
                Text = text,
                Location = loc,
                Size = size,
                BackColor = back,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                UseMnemonic = false,
                Font = font ?? Theme.Bold95
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.12f);
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        private static Button MakeTabButton(string text, Point loc, int width, Action onClick)
        {
            var btn = MakeButton(text, loc, new Size(width, 34), Theme.TabIdle, (s, e) => onClick(), Theme.Bold9);
            btn.ForeColor = Theme.Brown;
            return btn;
        }

        private static void HighlightTabs(Dictionary<Channel, Button> tabs, Channel active)
        {
            foreach (var kv in tabs)
            {
                bool isActive = kv.Key == active;
                kv.Value.BackColor = isActive ? Theme.Brown : Theme.TabIdle;
                kv.Value.ForeColor = isActive ? Color.White : Theme.Brown;
            }
        }

        private static void ClearAndDispose(FlowLayoutPanel panel)
        {
            panel.SuspendLayout();
            while (panel.Controls.Count > 0)
            {
                Control ctrl = panel.Controls[0];
                panel.Controls.RemoveAt(0);
                ctrl.Dispose();
            }
            panel.ResumeLayout();
        }

        // Chỉ tái sử dụng ảnh của đúng bàn và đúng số tiền đang hiển thị.
        private (int TableId, string Name, decimal Amount) _qrKey;
        private (int TableId, string Name, decimal Amount) PaymentKey =>
            (_selectedTableId, _selectedTableName, FinalTotal);

        private async Task<bool> EnsureQrAsync()
        {
            var key = PaymentKey;
            if (key.Amount <= 0 || key.TableId < 0) return false;
            if (picVietQR.Image != null && _qrKey.Equals(key)) return true;

            int revision = _qrRevision;
            Bitmap bitmap = null;
            try
            {
                if (_netClient.IsConnected && !UsesLocalBill)
                {
                    try { bitmap = await _netClient.GetVietQrBitmapAsync(key.Amount, key.Name); }
                    catch (Exception) { /* Thử phương án dự phòng phía POS ở dưới. */ }
                }
                if (IsDisposed || revision != _qrRevision) return false;
                if (bitmap == null || bitmap.Width <= 100)
                {
                    bitmap?.Dispose();
                    bitmap = null;
                    bool offline = UsesLocalBill || !_netClient.IsConnected;
                    bitmap = await Task.Run(() => offline
                        ? SmartPaymentService.GetOfflineQrBitmap(key.Amount, key.Name)
                        : SmartPaymentService.GetQrBitmap(key.Amount, key.Name));
                }
                if (IsDisposed || revision != _qrRevision || !key.Equals(PaymentKey)) return false;
                var previous = picVietQR.Image;
                picVietQR.Image = bitmap;
                _qrKey = key;
                bitmap = null; // PictureBox giữ ảnh cho đến khi hóa đơn thay đổi.
                previous?.Dispose();
                return true;
            }
            finally
            {
                bitmap?.Dispose();
            }
        }

        private Label _connectionLabel;

        private void UpdateConnectionLabel()
        {
            var ms = _netClient.LastHeartbeatMs;
            bool online = _netClient.IsConnected;
            _connectionLabel.ForeColor = online ? Theme.GreenDark : Theme.Red;
            _connectionLabel.Text = online
                ? $"{_netClient.TransportLabel}  ·  {(ms.HasValue ? $"{ms} ms" : "Đang đo độ trễ")}\n{_netClient.ServerHost}:{_netClient.ServerPort}"
                : "Chưa kết nối máy chủ";
        }

        private void ShowPendingOrders()
        {
            if (_orders == null) return;
            // Chụp danh sách một lần vì đồng bộ có thể tiếp tục khi cửa sổ đang mở.
            var snapshot = new List<OfflineBillSyncDTO>(_orders.Pending);
            using (var dialog = new Form
            {
                Text = $"Hóa đơn chờ đồng bộ lúc {DateTime.Now:HH:mm:ss}  •  {snapshot.Count} đơn",
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(850, 500),
                MinimumSize = new Size(680, 420)
            })
            {
                var grid = new DataGridView
                {
                    Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false,
                    AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                    RowHeadersVisible = false, BackgroundColor = Color.White,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    RowTemplate = { Height = 32 }, Font = Theme.Regular95
                };
                foreach (string title in new[] { "STT", "Bàn / Đơn", "Thời gian thu", "Thu ngân", "Hình thức", "Tổng tiền" })
                    grid.Columns.Add(title, title);
                grid.Columns[0].FillWeight = 35;
                grid.Columns[2].FillWeight = 128;
                foreach (DataGridViewColumn col in grid.Columns) col.SortMode = DataGridViewColumnSortMode.NotSortable;
                foreach (var tx in snapshot)
                {
                    int i = grid.Rows.Add(grid.Rows.Count + 1, tx.TableName,
                        tx.CheckOutTimeUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), tx.StaffUsername,
                        tx.PaymentMethod, $"{tx.FinalAmount:N0} đ");
                    grid.Rows[i].Tag = tx;
                }

                var details = new TextBox
                {
                    Dock = DockStyle.Bottom, Height = 155, Multiline = true, ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical, Font = Theme.Regular10, BackColor = Theme.BgBoard
                };
                void ShowDetails()
                {
                    if (!(grid.CurrentRow?.Tag is OfflineBillSyncDTO tx)) return;
                    var text = new StringBuilder();
                    text.AppendLine($"Mã giao dịch   {tx.ClientTxId}");
                    foreach (var item in tx.Items)
                    {
                        string note = string.IsNullOrWhiteSpace(item.Note) ? "" : $"   ({item.Note})";
                        text.AppendLine($"{item.Quantity} × {item.ProductName}   ·   {item.UnitPrice:N0} đ/món{note}");
                    }
                    details.Text = text.ToString();
                }
                grid.SelectionChanged += (s, e) => ShowDetails();
                dialog.Shown += (s, e) => ShowDetails();
                dialog.Controls.Add(grid);
                dialog.Controls.Add(details);
                dialog.ShowDialog(this);
            }
        }

        // ==================== DỰNG BỐ CỤC 3 CỘT MÀN HÌNH POS ====================

        private void BuildModernPosInterface()
        {
            this.Text = "Hệ thống Quản lý Quán Cafe - COFFEE FEFA (Nhóm 8)";
            this.ClientSize = new Size(1334, 802);
            var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            this.Size = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Theme.BgMain;
            this.DoubleBuffered = true;

            // 1. THANH HEADER TRÊN CÙNG (Đồng bộ 1 tông nền gọn gàng)
            const int contentWidth = 1320;
            int ScrollbarHeight() => ClientSize.Width < contentWidth ? SystemInformation.HorizontalScrollBarHeight : 0;
            Panel pnlTopHeader = new Panel
            {
                Dock = DockStyle.Top, Height = 58 + ScrollbarHeight(), BackColor = Theme.Brown, AutoScroll = true
            };
            ClientSizeChanged += (s, e) => pnlTopHeader.Height = 58 + ScrollbarHeight();

            Label lblBrand = new Label
            {
                Text = "COFFEE FEFA - NHÓM 8",
                Font = Theme.Brand,
                ForeColor = Theme.CreamText,
                Location = new Point(16, 17),
                AutoSize = true,
                UseMnemonic = false
            };

            Button btnOpenChat = MakeButton("Chat nội bộ", new Point(238, 11), new Size(108, 36), Theme.HeaderBtn, (s, e) =>
            {
                NetworkClient.Instance.ShowInAppChatAndStatsDialog(this, this.Text.Contains("Admin") ? "Quản lý" : "Thu ngân");
            });

            Button btnOpenKDS = MakeButton("Màn hình Pha chế", new Point(630, 11), new Size(205, 36), Theme.HeaderBtn, (s, e) =>
            {
                if (_kdsForm != null && !_kdsForm.IsDisposed)
                {
                    if (_kdsForm.WindowState == FormWindowState.Minimized)
                        _kdsForm.WindowState = FormWindowState.Normal;
                    _kdsForm.BringToFront();
                    _kdsForm.Activate();
                    return;
                }

                _kdsForm = new FrmKDS();
                _kdsForm.TopMost = true;
                _kdsForm.FormClosed += (s2, e2) => _kdsForm = null;
                _kdsForm.Show();
            });

            Button btnOpenMenu = MakeButton("Quản lý Thực đơn", new Point(855, 11), new Size(205, 36), Theme.HeaderBtn, (s, e) =>
            {
                using (FrmMenuManager menuForm = new FrmMenuManager())
                {
                    menuForm.ShowDialog(this);
                }
                LoadAllProducts();
            });

            Button btnOpenStats = MakeButton("Thống kê Doanh thu", new Point(1070, 11), new Size(205, 36), Theme.HeaderBtn, (s, e) =>
            {
                using (FrmStatistics frm = new FrmStatistics())
                {
                    frm.ShowDialog(this);
                }
            });

            pnlTopHeader.Controls.AddRange(new Control[] { lblBrand, btnOpenChat, btnOpenKDS, btnOpenMenu, btnOpenStats });

            // 2. CỘT TRÁI: KÊNH BÁN HÀNG & SƠ ĐỒ BÀN
            Panel pnlLeft = MakeCardPanel(new Point(15, 14), new Size(455, 680));

            Label lblAreaTitle = new Label
            {
                Text = "KÊNH BÁN HÀNG & SƠ ĐỒ ĐƠN",
                Font = Theme.SubHeader,
                ForeColor = Theme.Brown,
                Location = new Point(12, 12),
                AutoSize = true,
                UseMnemonic = false
            };

            Label lblLegend = new Label
            {
                Text = "Xanh: Trống  |  Cam: Có đơn",
                Font = Theme.Italic85,
                ForeColor = Color.DimGray,
                Location = new Point(282, 14),
                AutoSize = true
            };

            Button btnTabDineIn = MakeTabButton("Tại quán", new Point(12, 40), 98, () => SwitchChannelTab(Channel.DineIn));
            Button btnTabTakeAway = MakeTabButton("Mang về", new Point(114, 40), 98, () => SwitchChannelTab(Channel.TakeAway));
            Button btnTabShopeeXanh = MakeTabButton("Shopee & XanhSM", new Point(216, 40), 130, () => SwitchChannelTab(Channel.ShopeeXanh));
            Button btnTabGrab = MakeTabButton("GrabFood", new Point(350, 40), 93, () => SwitchChannelTab(Channel.Grab));

            _mainTabButtons = new Dictionary<Channel, Button>
            {
                { Channel.DineIn, btnTabDineIn },
                { Channel.TakeAway, btnTabTakeAway },
                { Channel.ShopeeXanh, btnTabShopeeXanh },
                { Channel.Grab, btnTabGrab }
            };

            flpTables = new FlowLayoutPanel
            {
                Location = new Point(12, 82),
                Size = new Size(431, 514),
                AutoScroll = true,
                BackColor = Theme.BgBoard
            };

            Button btnMoveTable = MakeButton("Chuyển bàn", new Point(12, 610), new Size(210, 48), Theme.SlateBtn, null, Theme.Bold95);
            Button btnMergeTable = MakeButton("Gộp bàn", new Point(233, 610), new Size(210, 48), Theme.BrownLight, null, Theme.Bold95);

            pnlLeft.Controls.AddRange(new Control[]
            {
                lblAreaTitle, lblLegend,
                btnTabDineIn, btnTabTakeAway, btnTabShopeeXanh, btnTabGrab,
                flpTables, btnMoveTable, btnMergeTable
            });

            // 3. CỘT GIỮA: GỌI MÓN, DANH SÁCH MÓN & DUYỆT GIẢM GIÁ
            Panel pnlCenter = MakeCardPanel(new Point(482, 14), new Size(515, 680));

            lblSelectedTable = new Label
            {
                Text = "CHƯA CHỌN BÀN / ĐƠN",
                Font = Theme.Header,
                ForeColor = Theme.Orange,
                Location = new Point(15, 12),
                AutoSize = true,
                UseMnemonic = false
            };

            Label lblSearch = new Label
            {
                Text = "Tìm món:",
                Font = Theme.Bold95,
                ForeColor = Theme.Brown,
                Location = new Point(15, 45),
                AutoSize = true
            };

            txtSearchProduct = new TextBox { Location = new Point(88, 42), Size = new Size(412, 27), Font = Theme.Regular10 };
            txtSearchProduct.TextChanged += txtSearchProduct_TextChanged;

            cboProducts = new ComboBox
            {
                Location = new Point(15, 77),
                Size = new Size(290, 32),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Theme.Regular10
            };

            nudQuantity = new NumericUpDown
            {
                Location = new Point(315, 77),
                Size = new Size(65, 32),
                Minimum = 1,
                Maximum = 50,
                Value = 1,
                Font = Theme.Regular10
            };

            Button btnAddItem = MakeButton("+ Thêm món", new Point(390, 75), new Size(110, 32), Theme.Green, null);

            Label lblNote = new Label
            {
                Text = "Ghi chú:",
                Font = Theme.Bold9,
                ForeColor = Theme.Brown,
                Location = new Point(15, 114),
                AutoSize = true
            };

            txtNote = new TextBox
            {
                MaxLength = 255,
                Location = new Point(88, 111),
                Size = new Size(412, 26),
                Font = Theme.Regular95
            };

            dgvBillDetails = new DataGridView
            {
                Location = new Point(15, 145),
                Size = new Size(485, 358),
                ReadOnly = true,
                AllowUserToAddRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Theme.BgGrid,
                BorderStyle = BorderStyle.FixedSingle,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                GridColor = Theme.BorderSubtle,
                EnableHeadersVisualStyles = false,
                RowTemplate = { Height = 34 },
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                Font = Theme.Regular95
            };
            dgvBillDetails.ColumnHeadersHeight = 36;
            dgvBillDetails.ColumnHeadersDefaultCellStyle.BackColor = Theme.BgMain;
            dgvBillDetails.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Brown;
            dgvBillDetails.ColumnHeadersDefaultCellStyle.Font = Theme.Bold9;
            dgvBillDetails.AlternatingRowsDefaultCellStyle.BackColor = Theme.BgBoard;
            dgvBillDetails.DefaultCellStyle.SelectionBackColor = Color.FromArgb(245, 224, 206);
            dgvBillDetails.DefaultCellStyle.SelectionForeColor = Theme.Brown;

            Button btnSendKitchen = MakeButton("GỬI PHA CHẾ", new Point(15, 512), new Size(485, 38), Theme.Blue, null);
            Button btnRemoveItem = MakeButton("Hủy món", new Point(15, 558), new Size(205, 36), Theme.Red, null, Theme.Bold9);

            Label lblDiscountTitle = new Label
            {
                Text = "Giảm (%):",
                Location = new Point(228, 566),
                AutoSize = true,
                Font = Theme.Bold95,
                ForeColor = Theme.Brown
            };

            nudDiscount = new NumericUpDown
            {
                Location = new Point(302, 563),
                Size = new Size(62, 28),
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Font = Theme.Regular10
            };

            Button btnApplyDiscount = MakeButton("Áp dụng", new Point(372, 558), new Size(128, 36), Theme.BrownLight, null, Theme.Bold9);

            Panel pnlTotalBox = new Panel { Location = new Point(15, 604), Size = new Size(485, 58), BackColor = Theme.Brown };
            lblTotalAmount = new Label
            {
                Text = "TỔNG THANH TOÁN: 0 VNĐ",
                Font = Theme.Total,
                ForeColor = Theme.CreamText,
                Location = new Point(15, 16),
                AutoSize = true
            };
            pnlTotalBox.Controls.Add(lblTotalAmount);

            pnlCenter.Controls.AddRange(new Control[]
            {
                lblSelectedTable, lblSearch, txtSearchProduct, cboProducts, nudQuantity,
                btnAddItem, lblNote, txtNote, dgvBillDetails, btnSendKitchen, btnRemoveItem,
                lblDiscountTitle, nudDiscount, btnApplyDiscount, pnlTotalBox
            });

            // 4. CỘT PHẢI: VIETQR, IN HÓA ĐƠN & THANH TOÁN
            Panel pnlRight = MakeCardPanel(new Point(1008, 14), new Size(312, 680));

            Label lblPayTitle = new Label
            {
                Text = "THANH TOÁN & IN HÓA ĐƠN",
                Font = Theme.SubHeader,
                ForeColor = Theme.Brown,
                Location = new Point(18, 12),
                AutoSize = true,
                UseMnemonic = false
            };

            Button btnGenerateQR = MakeButton("Tạo mã VietQR", new Point(18, 40), new Size(276, 38), Theme.Blue, btnGenerateQR_Click);

            picVietQR = new PictureBox
            {
                Location = new Point(18, 86),
                Size = new Size(276, 338),
                BackColor = Theme.BgBoard,
                BorderStyle = BorderStyle.FixedSingle,
                SizeMode = PictureBoxSizeMode.Zoom
            };

            Button btnPrintBill = MakeButton("Xem & In hóa đơn", new Point(18, 434), new Size(276, 40), Theme.SlateBtn, btnPrintBill_Click);

            Label lblMethod = new Label
            {
                Text = "Phương thức thanh toán:",
                Font = Theme.Bold95,
                ForeColor = Theme.Brown,
                Location = new Point(18, 486),
                AutoSize = true
            };

            cboPaymentMethod = new ComboBox
            {
                Location = new Point(18, 510),
                Size = new Size(276, 30),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = Theme.Bold10
            };
            cboPaymentMethod.Items.AddRange(new object[]
            {
                "Tiền mặt",
                "Chuyển khoản QR",
                "ShopeeFood / XanhSM",
                "GrabFood"
            });
            cboPaymentMethod.SelectedIndex = 0;

            Button btnConfirmPayment = MakeButton("XÁC NHẬN THANH TOÁN", new Point(18, 552), new Size(276, 58), Theme.Orange, null, Theme.Bold10);

            pnlRight.Controls.AddRange(new Control[]
            {
                lblPayTitle, btnGenerateQR, picVietQR, btnPrintBill,
                lblMethod, cboPaymentMethod, btnConfirmPayment
            });

            BindBillAction(btnMoveTable, () => TransferTableAsync(true));
            BindBillAction(btnMergeTable, () => TransferTableAsync(false));
            BindBillAction(btnAddItem, AddItemAsync);
            BindBillAction(btnSendKitchen, SendKitchenAsync);
            BindBillAction(btnRemoveItem, RemoveItemAsync);
            BindBillAction(btnApplyDiscount, ApplyDiscountAsync);
            BindBillAction(btnConfirmPayment, ConfirmPaymentAsync);

            _connectionLabel = new Label
            {
                Location = new Point(18, 618), Size = new Size(276, 50),
                Font = Theme.Bold9, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter
            };
            pnlRight.Controls.Add(_connectionLabel);
            if (components == null) components = new System.ComponentModel.Container();
            var clock = new Timer(components) { Interval = 2000 };
            clock.Tick += (s, e) => UpdateConnectionLabel();
            UpdateConnectionLabel();
            clock.Start();

            // Khi hiện thanh offline hoặc thu nhỏ cửa sổ, chỉ co vùng bàn, danh sách món và mã QR.
            const AnchorStyles bottomLeft = AnchorStyles.Bottom | AnchorStyles.Left;
            flpTables.Anchor = dgvBillDetails.Anchor = picVietQR.Anchor = AnchorStyles.Top | bottomLeft;
            foreach (Control control in new Control[]
            {
                btnMoveTable, btnMergeTable, btnSendKitchen, btnRemoveItem, lblDiscountTitle,
                nudDiscount, btnApplyDiscount, pnlTotalBox, btnPrintBill, lblMethod,
                cboPaymentMethod, btnConfirmPayment, _connectionLabel
            })
                control.Anchor = bottomLeft;

            var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            body.Controls.AddRange(new Control[] { pnlLeft, pnlCenter, pnlRight });
            body.SizeChanged += (s, e) =>
            {
                int available = body.Height - 28 - ScrollbarHeight();
                int height = Math.Max(520, Math.Min(680, available));
                pnlLeft.Height = pnlCenter.Height = pnlRight.Height = height;
                body.PerformLayout();
            };
            this.Controls.AddRange(new Control[] { body, pnlTopHeader });
        }

        // ==================== CÁC HỘP THOẠI (DIALOGS & IN ẤN) ====================

        private sealed class CancelQuantityDialog : Form
        {
            public int Quantity { get; private set; }

            public CancelQuantityDialog(string table, string product, string note, int available)
            {
                Text = $"Hủy món • {table}";
                ClientSize = new Size(440, 260);
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterParent;
                MaximizeBox = MinimizeBox = false;
                BackColor = Color.White;
                Font = Theme.Regular10;
                var title = new Label
                {
                    Text = $"{available} × {product}", Font = Theme.Header, ForeColor = Theme.Brown,
                    Location = new Point(20, 14), Size = new Size(400, 28),
                    AutoEllipsis = true, UseMnemonic = false
                };
                var detail = new Label
                {
                    Text = string.IsNullOrWhiteSpace(note) ? "Không có ghi chú" : note,
                    Location = new Point(20, 44), Size = new Size(400, 42),
                    AutoEllipsis = true, UseMnemonic = false, ForeColor = Theme.SlateBtn
                };
                var caption = new Label
                {
                    Text = "Số lượng hủy", Font = Theme.Bold10,
                    Location = new Point(20, 103), AutoSize = true
                };
                var input = new TextBox
                {
                    Text = "1", TextAlign = HorizontalAlignment.Center, Font = Theme.Header,
                    Location = new Point(232, 100), Width = 120, TabIndex = 0, AccessibleName = "Số lượng hủy"
                };
                var minus = MakeButton("−", new Point(180, 95), new Size(42, 36), Theme.SlateBtn);
                var plus = MakeButton("+", new Point(362, 95), new Size(42, 36), Theme.SlateBtn);
                var remaining = new Label
                {
                    Location = new Point(20, 148), Size = new Size(400, 36),
                    Font = Theme.Bold10, TextAlign = ContentAlignment.MiddleCenter
                };
                var back = MakeButton("Quay lại", new Point(20, 201), new Size(136, 40), Theme.SlateBtn);
                var confirm = MakeButton("", new Point(168, 201), new Size(252, 40), Theme.Red);
                back.DialogResult = DialogResult.Cancel;
                confirm.DialogResult = DialogResult.OK;
                void UpdateCount()
                {
                    // Không tự sửa số vượt giới hạn thành số tối đa, tránh hủy nhầm cả dòng.
                    bool valid = int.TryParse(input.Text.Trim(), out int count) && count >= 1 && count <= available;
                    Quantity = valid ? count : 0;
                    minus.Enabled = valid && count > 1;
                    plus.Enabled = valid && count < available;
                    confirm.Enabled = valid;
                    confirm.Text = valid && count == available ? "Hủy toàn bộ dòng món" : "Xác nhận hủy";
                    remaining.ForeColor = valid && count < available ? Theme.GreenDark : Theme.Red;
                    remaining.Text = valid ? $"Còn lại {available - count}"
                        : $"Nhập số nguyên từ 1 đến {available}.";
                }
                minus.Click += (s, e) => input.Text = (Quantity - 1).ToString();
                plus.Click += (s, e) => input.Text = (Quantity + 1).ToString();
                input.TextChanged += (s, e) => UpdateCount();
                Controls.AddRange(new Control[] { input, title, detail, caption, minus, plus, remaining, back, confirm });
                AcceptButton = confirm;
                CancelButton = back;
                Shown += (s, e) => { input.Focus(); input.SelectAll(); };
                UpdateCount();
            }
        }

        private async Task<ManagerVerifyResponseDTO> RequestManagerApprovalDialogAsync(string actionTitle)
        {
            var rejected = new ManagerVerifyResponseDTO { IsApproved = false, ManagerFullName = "" };

            using (Form authForm = new Form())
            {
                authForm.Text = "Yêu cầu Quản lý phê duyệt";
                authForm.ClientSize = new Size(470, 215);
                authForm.StartPosition = FormStartPosition.CenterParent;
                authForm.FormBorderStyle = FormBorderStyle.FixedDialog;
                authForm.MaximizeBox = false;
                authForm.MinimizeBox = false;
                authForm.BackColor = Color.White;

                Label lblHeader = new Label
                {
                    Text = $"Thao tác: {actionTitle}\n(Chỉ tài khoản Quản lý mới được phép thực hiện)",
                    Font = Theme.Bold95,
                    ForeColor = Theme.Red,
                    Location = new Point(20, 15),
                    UseMnemonic = false, AutoEllipsis = true, Size = new Size(430, 52)
                };

                Label lblUser = new Label { Text = "TK Quản lý:", Location = new Point(20, 72), AutoSize = true, Font = Theme.Regular10 };
                TextBox txtUser = new TextBox { Location = new Point(125, 69), Size = new Size(250, 28), Font = Theme.Regular10 };

                Label lblPass = new Label { Text = "Mật khẩu:", Location = new Point(20, 112), AutoSize = true, Font = Theme.Regular10 };
                TextBox txtPass = new TextBox { Location = new Point(125, 109), Size = new Size(250, 28), Font = Theme.Regular10, UseSystemPasswordChar = true };

                Button btnOk = MakeButton("Duyệt thao tác", new Point(125, 155), new Size(140, 36), Theme.Green);
                btnOk.DialogResult = DialogResult.OK;

                Button btnCancel = MakeButton("Hủy bỏ", new Point(275, 155), new Size(100, 36), Color.Gray, null, Theme.Regular95);
                btnCancel.DialogResult = DialogResult.Cancel;

                authForm.Controls.AddRange(new Control[] { lblHeader, lblUser, txtUser, lblPass, txtPass, btnOk, btnCancel });
                authForm.AcceptButton = btnOk;
                authForm.CancelButton = btnCancel;

                if (authForm.ShowDialog(this) != DialogResult.OK) return rejected;

                try
                {
                    Cursor.Current = Cursors.WaitCursor;
                    var result = await _netClient.VerifyManagerAccountAsync(txtUser.Text.Trim(), txtPass.Text);
                    if (result != null && result.IsApproved)
                    {
                        return result;
                    }
                }
                catch (Exception ex)
                {
                    ShowError("Lỗi xác thực tài khoản: " + ex.Message);
                    return rejected;
                }
                finally
                {
                    Cursor.Current = Cursors.Default;
                }

                ShowError("Sai thông tin đăng nhập hoặc tài khoản không có quyền Quản lý!", "Từ chối phê duyệt");
                return rejected;
            }
        }

        private TableDTO ShowVisualTableSelectorDialog(bool isMoveToEmptyMode)
        {
            TableDTO chosenTable = null;
            Channel modalChannel = _currentChannel;

            using (Form pickerForm = new Form())
            {
                pickerForm.Text = isMoveToEmptyMode
                    ? $"CHUYỂN BÀN: Chọn bàn TRỐNG để chuyển [{_selectedTableName}] sang"
                    : $"GỘP BÀN: Chọn bàn ĐANG CÓ KHÁCH để gộp [{_selectedTableName}] vào";
                pickerForm.Size = new Size(680, 560);
                pickerForm.StartPosition = FormStartPosition.CenterParent;
                pickerForm.FormBorderStyle = FormBorderStyle.FixedDialog;
                pickerForm.MaximizeBox = false;
                pickerForm.MinimizeBox = false;
                pickerForm.BackColor = Theme.BgMain;

                Label lblInstruction = new Label
                {
                    Text = isMoveToEmptyMode ? $"Đang chuyển từ [{_selectedTableName}]" : $"Đang gộp từ [{_selectedTableName}]",
                    Font = Theme.Bold10,
                    ForeColor = Theme.Brown,
                    Location = new Point(15, 12),
                    AutoSize = true
                };

                FlowLayoutPanel flpModalTables = new FlowLayoutPanel
                {
                    Location = new Point(15, 82),
                    Size = new Size(635, 365),
                    AutoScroll = true,
                    BackColor = Color.White,
                    BorderStyle = BorderStyle.FixedSingle
                };

                Label lblPickedStatus = new Label
                {
                    Text = "Chưa chọn bàn đích nào",
                    Font = Theme.SubHeader,
                    ForeColor = Theme.Red,
                    Location = new Point(15, 465),
                    AutoSize = true
                };

                Button btnConfirmPick = MakeButton("XÁC NHẬN THỰC HIỆN", new Point(380, 458), new Size(270, 44), Theme.Green, (s, e) =>
                {
                    pickerForm.DialogResult = DialogResult.OK;
                    pickerForm.Close();
                }, Theme.Bold10);
                btnConfirmPick.Enabled = false;

                var modalTabs = new Dictionary<Channel, Button>();
                Action renderModalCards = null;

                void SwitchModalTab(Channel ch)
                {
                    modalChannel = ch;
                    chosenTable = null;
                    btnConfirmPick.Enabled = false;
                    lblPickedStatus.Text = "Chưa chọn bàn đích nào";
                    renderModalCards();
                }

                modalTabs[Channel.DineIn] = MakeTabButton("Tại quán", new Point(15, 42), 140, () => SwitchModalTab(Channel.DineIn));
                modalTabs[Channel.TakeAway] = MakeTabButton("Mang về", new Point(162, 42), 145, () => SwitchModalTab(Channel.TakeAway));
                modalTabs[Channel.ShopeeXanh] = MakeTabButton("Shopee & XanhSM", new Point(314, 42), 175, () => SwitchModalTab(Channel.ShopeeXanh));
                modalTabs[Channel.Grab] = MakeTabButton("GrabFood", new Point(496, 42), 154, () => SwitchModalTab(Channel.Grab));

                renderModalCards = () =>
                {
                    HighlightTabs(modalTabs, modalChannel);
                    ClearAndDispose(flpModalTables);
                    flpModalTables.SuspendLayout();

                    foreach (TableDTO t in _cachedTables)
                    {
                        if (GetChannel(t.TableName) != modalChannel) continue;
                        if (t.TableId == _selectedTableId || _orders?.FindDraft(t.TableId) != null) continue;

                        bool isEmpty = t.Status == StatusEmpty;
                        bool isSelectable = isMoveToEmptyMode ? isEmpty : t.Status == "Có khách";
                        bool isTicked = chosenTable != null && chosenTable.TableId == t.TableId;

                        string cardText = isTicked
                            ? $"[ĐÃ CHỌN]\n{t.TableName}\n({t.Status})"
                            : $"{t.TableName}\n({t.Status})";

                        Button card = MakeButton(cardText, Point.Empty, new Size(142, 98), Color.White);
                        card.Margin = new Padding(7);
                        card.Enabled = isSelectable;
                        card.Cursor = isSelectable ? Cursors.Hand : Cursors.No;

                        if (isTicked)
                        {
                            card.BackColor = Theme.GreenBright;
                            card.ForeColor = Color.White;
                            card.FlatAppearance.BorderSize = 3;
                            card.FlatAppearance.BorderColor = Theme.GreenDark;
                        }
                        else if (isSelectable)
                        {
                            card.BackColor = isEmpty ? Color.FromArgb(236, 248, 241) : Color.FromArgb(253, 240, 234);
                            card.ForeColor = Theme.Brown;
                            card.FlatAppearance.BorderSize = 2;
                            card.FlatAppearance.BorderColor = isEmpty ? Theme.Green : Theme.Orange;
                        }
                        else
                        {
                            card.BackColor = Color.FromArgb(238, 238, 238);
                            card.ForeColor = Color.DarkGray;
                            card.FlatAppearance.BorderSize = 1;
                            card.FlatAppearance.BorderColor = Color.Silver;
                        }

                        card.Click += (s, e) =>
                        {
                            chosenTable = t;
                            lblPickedStatus.Text = $"Đã chọn: {t.TableName} ({t.Status})";
                            lblPickedStatus.ForeColor = Theme.Green;
                            btnConfirmPick.Enabled = true;
                            renderModalCards();
                        };

                        flpModalTables.Controls.Add(card);
                    }

                    flpModalTables.ResumeLayout();
                };

                pickerForm.Controls.AddRange(new Control[]
                {
                    lblInstruction,
                    modalTabs[Channel.DineIn], modalTabs[Channel.TakeAway],
                    modalTabs[Channel.ShopeeXanh], modalTabs[Channel.Grab],
                    flpModalTables, lblPickedStatus, btnConfirmPick
                });

                renderModalCards();
                bool ok = pickerForm.ShowDialog(this) == DialogResult.OK;
                ClearAndDispose(flpModalTables);
                return ok ? chosenTable : null;
            }
        }

        private string BuildReceiptText(DataTable dtItems, string method)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("        COFFEE FEFA - NHÓM 8");
            sb.AppendLine("      ĐC: Công Viên Thủy Tinh");
            sb.AppendLine("==========================================");
            sb.AppendLine("          PHIẾU TẠM TÍNH / HÓA ĐƠN");
            sb.AppendLine($"Bàn / Đơn : {_selectedTableName}");
            sb.AppendLine($"Thời gian : {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
            sb.AppendLine($"Hình thức : {method}");
            sb.AppendLine("------------------------------------------");
            sb.AppendLine(string.Format("{0,-18} {1,3} {2,9} {3,9}", "Tên món", "SL", "Đ.Giá", "T.Tiền"));
            sb.AppendLine("------------------------------------------");

            foreach (DataRow row in dtItems.Rows)
            {
                string name = row["Tên món"].ToString();
                if (name.Length > 17) name = name.Substring(0, 17);
                int qty = Convert.ToInt32(row["SL"]);
                decimal price = Convert.ToDecimal(row["Đơn giá"]);
                decimal sub = Convert.ToDecimal(row["Thành tiền"]);
                sb.AppendLine(string.Format("{0,-18} {1,3} {2,9:N0} {3,9:N0}", name, qty, price, sub));
            }

            sb.AppendLine("------------------------------------------");
            sb.AppendLine($"Tạm tính          : {_currentRawTotal:N0} VNĐ");
            sb.AppendLine($"Giảm giá          : {_approvedDiscountPercent}%");
            sb.AppendLine($"TỔNG THANH TOÁN   : {FinalTotal:N0} VNĐ");
            sb.AppendLine("==========================================");
            return sb.ToString();
        }

        private void ShowReceiptPreviewDialog(string receiptContent)
        {
            int revision = _qrRevision;
            using (Form billForm = new Form())
            {
                billForm.Text = $"Phiếu Tính Tiền - {_selectedTableName}";
                billForm.Size = new Size(440, Math.Min(720, Screen.FromControl(this).WorkingArea.Height));
                billForm.StartPosition = FormStartPosition.CenterParent;
                billForm.BackColor = Color.White;

                Panel pnlReceipt = new Panel
                {
                    Dock = DockStyle.Fill,
                    AutoScroll = true,
                    BackColor = Color.White,
                    Padding = new Padding(20)
                };

                Label lblReceiptText = new Label
                {
                    Text = receiptContent,
                    Font = Theme.Receipt,
                    Location = new Point(20, 15),
                    AutoSize = true
                };

                PictureBox picBillQR = new PictureBox
                {
                    Location = new Point(85, lblReceiptText.PreferredHeight + 25),
                    Size = new Size(240, 270),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    BorderStyle = BorderStyle.FixedSingle
                };

                var status = new Label
                {
                    Location = new Point(20, lblReceiptText.PreferredHeight + 22),
                    Size = new Size(370, 26),
                    ForeColor = Theme.SlateBtn,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Text = FinalTotal > 0 ? "Đang tạo VietQR… Có thể in ngay không kèm mã." : "Hóa đơn không cần thanh toán."
                };
                picBillQR.Top = status.Bottom + 4;
                picBillQR.Visible = false;

                Button btnPrintPdf = MakeButton(
                    "Xuất Máy In / Lưu File PDF",
                    Point.Empty,
                    new Size(280, 44),
                    Theme.Blue,
                    (s2, e2) =>
                    {
                        if (revision != _qrRevision) return;
                        using (PrintDocument pd = new PrintDocument())
                        {
                            pd.PrintPage += (senderPrint, args) =>
                            {
                                SizeF textSize = args.Graphics.MeasureString(receiptContent, Theme.Receipt);
                                args.Graphics.DrawString(receiptContent, Theme.Receipt, Brushes.Black, new PointF(20, 20));

                                if (picBillQR.Image != null)
                                {
                                    int qrY = (int)Math.Ceiling(textSize.Height) + 35;
                                    args.Graphics.DrawImage(picBillQR.Image, new Rectangle(60, qrY, 220, 250));
                                }
                            };

                            using (PrintDialog pDialog = new PrintDialog { Document = pd })
                            {
                                if (pDialog.ShowDialog(billForm) == DialogResult.OK && revision == _qrRevision)
                                {
                                    try { pd.Print(); }
                                    catch (Exception ex) { ShowError("Không in được phiếu. " + ex.Message); }
                                }
                            }
                        }
                    },
                    Theme.Bold10);

                btnPrintPdf.Dock = DockStyle.Bottom;
                pnlReceipt.Controls.AddRange(new Control[] { lblReceiptText, picBillQR, status });
                billForm.Controls.Add(pnlReceipt);
                billForm.Controls.Add(btnPrintPdf);
                billForm.Shown += async (s, e) =>
                {
                    if (FinalTotal <= 0) return;
                    try
                    {
                        bool ready = await EnsureQrAsync();
                        if (!ready || !billForm.Visible || revision != _qrRevision) return;
                        picBillQR.Image = new Bitmap(picVietQR.Image);
                        status.Text = "Quét mã VietQR bên dưới để thanh toán";
                        picBillQR.Visible = true;
                    }
                    catch (Exception)
                    {
                        if (billForm.Visible) status.Text = "Không tải được VietQR. Vẫn có thể in phiếu.";
                    }
                };
                _receiptPreview = billForm;
                try { billForm.ShowDialog(this); }
                finally
                {
                    _receiptPreview = null;
                    picBillQR.Image?.Dispose();
                }
                if (!IsDisposed && revision != _qrRevision)
                    Warn("Hóa đơn đã thay đổi. Hãy xem lại phiếu trước khi in.");
            }
        }

        private void FrmMainPOS_Load(object sender, EventArgs e)
        {
        }
    }
}
