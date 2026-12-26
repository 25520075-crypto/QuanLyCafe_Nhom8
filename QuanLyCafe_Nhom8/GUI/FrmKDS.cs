using System;
using System.Data;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using QuanLyCafe_Nhom8.Services;
using Protocol;

namespace QuanLyCafe_Nhom8.GUI
{
    public partial class FrmKDS : Form
    {
        private readonly NetworkClient _netClient = NetworkClient.Instance;
        private DataGridView dgvPending;
        private Button btnCompleteItem;
        private Button btnRefresh;
        private Label lblCount;
        private Label lblTcpStatus;
        private const string WaitColumn = "Chờ tại KDS";
        private bool _isLoadingOrders;
        private bool _reloadRequested;
        private string _statusWarning;

        public FrmKDS()
        {
            InitializeComponent();
            BuildKdsInterface();

            _netClient.Start();
            _netClient.OnServerEventReceived += OnTcpEventReceived;
            _netClient.OnConnectionStateChanged += OnTcpConnectionChanged;

            this.Shown += async (s, e) => await LoadPendingOrdersAsync();
        }

        private void BuildKdsInterface()
        {
            this.Text = "Màn hình Quầy Pha Chế Real-time (TCP Socket Client) - Nhóm 8";
            this.Size = new Size(920, 600);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(248, 245, 241);

            Panel pnlHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 65,
                BackColor = Color.FromArgb(62, 39, 35)
            };

            Label lblTitle = new Label
            {
                Text = "QUẦY PHA CHẾ ",
                Font = new Font("Segoe UI", 13.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(255, 236, 179),
                Location = new Point(20, 10),
                AutoSize = true
            };

            lblTcpStatus = new Label
            {
                Font = new Font("Segoe UI", 9f, FontStyle.Italic),
                Location = new Point(22, 38),
                Size = new Size(690, 23),
                AutoEllipsis = true
            };

            lblCount = new Label
            {
                Text = "Đang chờ: 0 món",
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                ForeColor = Color.White,
                Location = new Point(730, 22),
                AutoSize = true
            };

            pnlHeader.Controls.Add(lblTitle);
            pnlHeader.Controls.Add(lblTcpStatus);
            pnlHeader.Controls.Add(lblCount);

            dgvPending = new DataGridView
            {
                Location = new Point(20, 85),
                Size = new Size(865, 395),
                ReadOnly = true,
                AllowUserToAddRows = false,
                MultiSelect = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                RowTemplate = { Height = 38 },
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                Font = new Font("Segoe UI", 10)
            };
            dgvPending.ColumnHeadersHeight = 40;
            dgvPending.CellFormatting += (sender, e) =>
            {
                if (!(e.Value is DateTime firstSeenUtc)) return;
                int minutes = (int)(DateTime.UtcNow - firstSeenUtc).TotalMinutes;
                e.Value = minutes < 1 ? "< 1 phút" : $"{minutes} phút";
                e.FormattingApplied = true;
            };

            // Chỉ cập nhật đồng hồ và độ trễ trên giao diện, không truy vấn định kỳ.
            if (components == null) components = new System.ComponentModel.Container();
            var clock = new Timer(components) { Interval = 10000 };
            clock.Tick += (s, e) =>
            {
                UpdateConnectionLabel();
                if (dgvPending.Columns.Contains(WaitColumn))
                    dgvPending.InvalidateColumn(dgvPending.Columns[WaitColumn].Index);
            };
            UpdateConnectionLabel();
            clock.Start();

            btnCompleteItem = new Button
            {
                Text = "✔ HOÀN THÀNH ",
                Location = new Point(20, 495),
                Size = new Size(650, 48),
                BackColor = Color.FromArgb(39, 174, 96),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnCompleteItem.FlatAppearance.BorderSize = 0;
            btnCompleteItem.Click += btnCompleteItem_Click;

            btnRefresh = new Button
            {
                Text = "🔄 Đồng bộ TCP",
                Location = new Point(685, 495),
                Size = new Size(200, 48),
                BackColor = Color.FromArgb(109, 76, 65),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 10, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnRefresh.FlatAppearance.BorderSize = 0;
            btnRefresh.Click += async (s, e) => await LoadPendingOrdersAsync();

            this.Controls.Add(pnlHeader);
            this.Controls.Add(dgvPending);
            this.Controls.Add(btnCompleteItem);
            this.Controls.Add(btnRefresh);
        }

        private void OnTcpEventReceived(MsgType msgType, string payload)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;

            if (msgType == MsgType.KDS_NEW_ORDER || msgType == MsgType.KDS_ITEM_DONE ||
                msgType == MsgType.TABLE_STATUS_CHANGED)
            {
                this.BeginInvoke(new Action(async () =>
                {
                    if (this.IsDisposed) return;
                    await LoadPendingOrdersAsync();
                    if (!IsDisposed && msgType == MsgType.KDS_NEW_ORDER)
                    {
                        SmartPaymentService.PlaySuccessSound();
                    }
                }));
            }
        }

        private void OnTcpConnectionChanged(bool connected, string statusText)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;

            this.BeginInvoke(new Action(async () =>
            {
                if (this.IsDisposed) return;
                _statusWarning = connected ? null : statusText;
                UpdateConnectionLabel();
                if (connected)
                {
                    await LoadPendingOrdersAsync();
                }
            }));
        }

        private void UpdateConnectionLabel()
        {
            var latency = _netClient.LastHeartbeatMs;
            string ping = latency.HasValue ? $"   •   {latency} ms" : "";
            lblTcpStatus.Text = _statusWarning ??
                $"{_netClient.TransportLabel}   •   {_netClient.ServerHost}:{_netClient.ServerPort}{ping}";
            lblTcpStatus.ForeColor = _statusWarning == null && _netClient.IsConnected
                ? Color.FromArgb(129, 199, 132) : Color.FromArgb(255, 183, 77);
        }

        private async Task LoadPendingOrdersAsync()
        {
            if (IsDisposed) return;
            if (_isLoadingOrders)
            {
                _reloadRequested = true;
                return;
            }
            _isLoadingOrders = true;
            try
            {
                do
                {
                    // Nhiều sự kiện trong lúc chờ TCP chỉ cần một lần tải tiếp theo.
                    _reloadRequested = false;
                    try
                    {
                        DataTable orders = await _netClient.GetPendingKitchenItemsAsync();
                        if (IsDisposed) return;
                        UpdatePendingGrid(orders);
                        _statusWarning = null;
                    }
                    catch (Exception ex)
                    {
                        if (IsDisposed) return;
                        _statusWarning = $"Chưa cập nhật được KDS. {ex.Message}";
                    }
                    UpdateConnectionLabel();
                }
                while (_reloadRequested);
            }
            finally
            {
                _isLoadingOrders = false;
            }
        }

        private void UpdatePendingGrid(DataTable orders)
        {
            orders.PrimaryKey = new[] { orders.Columns["Mã"] };
            var current = dgvPending.DataSource as DataTable;
            if (current == null)
            {
                current = orders.Clone();
                // Giờ gọi từ máy chủ là giờ mở hóa đơn, không phải lúc từng món tới quầy.
                current.Columns.Add(WaitColumn, typeof(DateTime));
                dgvPending.DataSource = current;
                var cols = dgvPending.Columns;
                cols["Mã"].Visible = false;
                cols["Trạng thái"].Visible = false;
                cols["Giờ gọi"].HeaderText = "Mở đơn";
                cols["Số lượng"].HeaderText = "SL";
                cols["Số lượng"].FillWeight = 40;
                cols["Tên món cần pha"].FillWeight = 155;
                cols["Ghi chú"].FillWeight = 165;
                cols["Ghi chú"].DefaultCellStyle.ForeColor = Color.FromArgb(198, 40, 40);
                cols["Ghi chú"].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                cols[WaitColumn].ToolTipText = "Tính từ lần đầu món xuất hiện trên màn hình này. Mở lại KDS sẽ đếm lại.";
                dgvPending.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            }

            // Cập nhật theo BillDetailId để giữ nguyên lựa chọn và thời gian khi chuyển bàn.
            int? selected = dgvPending.CurrentRow?.Cells["Mã"].Value as int?;
            var now = DateTime.UtcNow;
            foreach (DataRow incoming in orders.Rows)
            {
                DataRow row = current.Rows.Find(incoming["Mã"]);
                if (row == null)
                {
                    current.Rows.Add(incoming.ItemArray)[WaitColumn] = now;
                    continue;
                }
                foreach (DataColumn col in orders.Columns)
                {
                    if (!Equals(row[col.ColumnName], incoming[col])) row[col.ColumnName] = incoming[col];
                }
            }
            for (int i = current.Rows.Count - 1; i >= 0; i--)
                if (!orders.Rows.Contains(current.Rows[i]["Mã"])) current.Rows.RemoveAt(i);

            if (selected.HasValue && !orders.Rows.Contains(selected.Value))
                dgvPending.CurrentCell = null;
            lblCount.Text = $"Đang chờ: {current.Rows.Count} món";
        }

        private async void btnCompleteItem_Click(object sender, EventArgs e)
        {
            if (dgvPending.CurrentRow == null)
            {
                MessageBox.Show("Vui lòng chọn một món trong danh sách để hoàn thành!", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int billDetailId = Convert.ToInt32(dgvPending.CurrentRow.Cells[0].Value);
            string tableName = dgvPending.CurrentRow.Cells[1].Value.ToString();
            string productName = dgvPending.CurrentRow.Cells[2].Value.ToString();

            btnCompleteItem.Enabled = false;
            try
            {
                await _netClient.MarkKitchenItemDoneAsync(billDetailId, tableName, productName);
                SmartPaymentService.PlaySuccessSound();
                await LoadPendingOrdersAsync();
                MessageBox.Show($"Đã hoàn thành món [{productName}] cho [{tableName}] và báo về máy Thu ngân qua TCP!", "Quầy Bar (TCP)", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Không thể hoàn thành món (kiểm tra lại kết nối Server):\n" + ex.Message, "Lỗi TCP", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!btnCompleteItem.IsDisposed) btnCompleteItem.Enabled = true;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _netClient.OnServerEventReceived -= OnTcpEventReceived;
            _netClient.OnConnectionStateChanged -= OnTcpConnectionChanged;
            base.OnFormClosing(e);
        }

        private void FrmKDS_Load(object sender, EventArgs e)
        {

        }
    }
}
