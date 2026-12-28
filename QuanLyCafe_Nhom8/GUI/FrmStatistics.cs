using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Newtonsoft.Json;
using Protocol;
using QuanLyCafe_Nhom8.Services;

namespace QuanLyCafe_Nhom8.GUI
{
    public class FrmStatistics : Form
    {
        DateTimePicker dtpTu = new DateTimePicker();
        DateTimePicker dtpDen = new DateTimePicker();
        Button btnLoc = new Button();
        Button btnHomNay = new Button();
        Button btn7Ngay = new Button();
        Button btnThangNay = new Button();

        Button btnXuat = new Button();
        Button btnChotCa = new Button();
        Button btnHuy = new Button();

        Label lblDon = new Label();
        Label lblTien = new Label();
        Label lblGiamGia = new Label();

        DataGridView dgv = new DataGridView();
        Panel pnlChart = new Panel();

        int soDon = 0;
        decimal tongTien = 0;
        decimal tongGiamGia = 0;
        Dictionary<string, decimal> doanhThuTheoNgay = new Dictionary<string, decimal>();

        public FrmStatistics()
        {
            InitUI();
            this.Shown += (s, e) => LoadData();
        }

        private void InitUI()
        {
            this.Text = "Thống Kê Doanh Thu & Giám Sát Nội Bộ";
            this.Size = new Size(1060, 600);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(248, 245, 240);

            Label l1 = new Label() { Text = "Từ:", Location = new Point(20, 23), AutoSize = true, Font = new Font("Segoe UI", 9.5f) };
            dtpTu.Location = new Point(52, 20);
            dtpTu.Width = 125;
            dtpTu.Format = DateTimePickerFormat.Short;
            dtpTu.Value = DateTime.Now.AddDays(-7);

            Label l2 = new Label() { Text = "Đến:", Location = new Point(190, 23), AutoSize = true, Font = new Font("Segoe UI", 9.5f) };
            dtpDen.Location = new Point(228, 20);
            dtpDen.Width = 125;
            dtpDen.Format = DateTimePickerFormat.Short;

            btnLoc.Text = "Lọc dữ liệu";
            btnLoc.Location = new Point(368, 18);
            btnLoc.Size = new Size(95, 28);
            btnLoc.BackColor = Color.FromArgb(111, 78, 55);
            btnLoc.ForeColor = Color.White;
            btnLoc.FlatStyle = FlatStyle.Flat;
            btnLoc.Click += (s, e) => LoadData();

            StyleQuickButton(btnHomNay, "Hôm nay", 485);
            btnHomNay.Click += (s, e) =>
            {
                dtpTu.Value = DateTime.Now.Date;
                dtpDen.Value = DateTime.Now.Date;
                LoadData();
            };

            StyleQuickButton(btn7Ngay, "7 ngày qua", 575);
            btn7Ngay.Click += (s, e) =>
            {
                dtpTu.Value = DateTime.Now.AddDays(-7);
                dtpDen.Value = DateTime.Now.Date;
                LoadData();
            };

            StyleQuickButton(btnThangNay, "Tháng này", 675);
            btnThangNay.Click += (s, e) =>
            {
                dtpTu.Value = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
                dtpDen.Value = DateTime.Now.Date;
                LoadData();
            };

            lblDon.Text = "Số đơn: 0";
            lblDon.Location = new Point(20, 65);
            lblDon.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            lblDon.ForeColor = Color.FromArgb(60, 40, 30);
            lblDon.AutoSize = true;

            lblTien.Text = "Doanh thu: 0 VNĐ";
            lblTien.Location = new Point(180, 65);
            lblTien.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            lblTien.ForeColor = Color.FromArgb(180, 45, 35);
            lblTien.AutoSize = true;

            lblGiamGia.Text = "Tổng giảm giá: 0 VNĐ";
            lblGiamGia.Location = new Point(430, 65);
            lblGiamGia.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            lblGiamGia.ForeColor = Color.FromArgb(180, 110, 20);
            lblGiamGia.AutoSize = true;

            dgv.Location = new Point(20, 100);
            dgv.Size = new Size(580, 380);
            dgv.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            dgv.ReadOnly = true;
            dgv.AllowUserToAddRows = false;
            dgv.BackgroundColor = Color.White;
            dgv.BorderStyle = BorderStyle.FixedSingle;
            dgv.RowPrePaint += Dgv_RowPrePaint;

            pnlChart.Location = new Point(615, 100);
            pnlChart.Size = new Size(410, 380);
            pnlChart.BackColor = Color.White;
            pnlChart.BorderStyle = BorderStyle.FixedSingle;
            pnlChart.Paint += PnlChart_Paint;

            btnXuat.Text = "Xuất báo cáo CSV";
            btnXuat.Location = new Point(20, 500);
            btnXuat.Size = new Size(140, 34);
            btnXuat.BackColor = Color.FromArgb(46, 125, 50);
            btnXuat.ForeColor = Color.White;
            btnXuat.FlatStyle = FlatStyle.Flat;
            btnXuat.Click += BtnXuat_Click;

            btnChotCa.Text = "Chốt ca & Gửi nội bộ";
            btnChotCa.Location = new Point(175, 500);
            btnChotCa.Size = new Size(165, 34);
            btnChotCa.BackColor = Color.FromArgb(25, 118, 210);
            btnChotCa.ForeColor = Color.White;
            btnChotCa.FlatStyle = FlatStyle.Flat;
            btnChotCa.Click += BtnChotCa_Click;

            btnHuy.Text = "Giám sát hủy món";
            btnHuy.Location = new Point(355, 500);
            btnHuy.Size = new Size(155, 34);
            btnHuy.BackColor = Color.FromArgb(198, 40, 40);
            btnHuy.ForeColor = Color.White;
            btnHuy.FlatStyle = FlatStyle.Flat;
            btnHuy.Click += BtnHuy_Click;

            this.Controls.AddRange(new Control[]
            {
                l1, dtpTu, l2, dtpDen, btnLoc, btnHomNay, btn7Ngay, btnThangNay,
                lblDon, lblTien, lblGiamGia, dgv, pnlChart,
                btnXuat, btnChotCa, btnHuy
            });
        }

        private void StyleQuickButton(Button btn, string text, int x)
        {
            btn.Text = text;
            btn.Location = new Point(x, 19);
            btn.Size = new Size(85, 26);
            btn.BackColor = Color.White;
            btn.ForeColor = Color.FromArgb(90, 60, 45);
            btn.FlatStyle = FlatStyle.Flat;
            btn.Font = new Font("Segoe UI", 8.5f);
        }

        private async void LoadData()
        {
            if (this.IsDisposed) return;
            btnLoc.Enabled = false;
            try
            {
                var res = await NetworkClient.Instance.SendRequestAsync(MsgType.STATS_REVENUE_REQ, new
                {
                    FromDate = dtpTu.Value.Date.ToString("yyyy-MM-dd"),
                    ToDate = dtpDen.Value.Date.ToString("yyyy-MM-dd")
                });

                if (this.IsDisposed) return;

                if (res == null || !res.Success)
                {
                    MessageBox.Show(res?.Message ?? "Không thể kết nối Server!", "Lỗi tải thống kê");
                    return;
                }

                List<BillStatDTO> rows = string.IsNullOrWhiteSpace(res.PayloadJson)
                    ? new List<BillStatDTO>()
                    : (JsonConvert.DeserializeObject<List<BillStatDTO>>(res.PayloadJson) ?? new List<BillStatDTO>());

                dgv.DataSource = rows;

                soDon = rows.Count;
                tongTien = 0;
                tongGiamGia = 0;
                doanhThuTheoNgay.Clear();

                foreach (var r in rows)
                {
                    decimal amount = r.TotalAmount;
                    tongTien += amount;

                    if (r.DiscountPercent > 0 && r.DiscountPercent < 100)
                    {
                        decimal disc = r.DiscountPercent;
                        tongGiamGia += (amount / (1 - disc / 100m)) - amount;
                    }

                    DateTime timeRef = r.CheckOutTime ?? r.CheckInTime;
                    string ngay = timeRef.ToString("dd/MM");
                    if (!doanhThuTheoNgay.ContainsKey(ngay)) doanhThuTheoNgay[ngay] = 0;
                    doanhThuTheoNgay[ngay] += amount;
                }

                lblDon.Text = "Số đơn: " + soDon;
                lblTien.Text = "Doanh thu: " + tongTien.ToString("N0") + " VNĐ";
                lblGiamGia.Text = "Tổng giảm giá: " + tongGiamGia.ToString("N0") + " VNĐ";
                pnlChart.Invalidate();
            }
            catch (Exception ex)
            {
                if (!this.IsDisposed)
                    MessageBox.Show("Lỗi tải thống kê: " + ex.Message);
            }
            finally
            {
                if (!btnLoc.IsDisposed) btnLoc.Enabled = true;
            }
        }

        private void Dgv_RowPrePaint(object sender, DataGridViewRowPrePaintEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= dgv.Rows.Count) return;
            if (!dgv.Columns.Contains("DiscountPercent")) return;

            var cell = dgv.Rows[e.RowIndex].Cells["DiscountPercent"];
            if (cell?.Value != null && cell.Value != DBNull.Value)
            {
                decimal disc = Convert.ToDecimal(cell.Value);
                if (disc > 0)
                    dgv.Rows[e.RowIndex].DefaultCellStyle.BackColor = Color.FromArgb(255, 243, 224);
            }
        }

        private void PnlChart_Paint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (Font titleFont = new Font("Segoe UI", 10.5f, FontStyle.Bold))
            using (Brush titleBrush = new SolidBrush(Color.FromArgb(90, 60, 45)))
            {
                g.DrawString("BIỂU ĐỒ DOANH THU THEO NGÀY", titleFont, titleBrush, 15, 14);
            }

            if (doanhThuTheoNgay.Count == 0)
            {
                using (Font emptyFont = new Font("Segoe UI", 9.5f, FontStyle.Italic))
                {
                    g.DrawString("Chưa có dữ liệu doanh thu trong khoảng thời gian này.", emptyFont, Brushes.Gray, 35, 180);
                }
                return;
            }

            var items = doanhThuTheoNgay.Reverse().Take(7).ToList();
            decimal maxVal = items.Max(x => x.Value);
            if (maxVal <= 0) maxVal = 1;

            int marginLeft = 25;
            int marginBottom = 45;
            int chartTop = 55;
            int chartHeight = pnlChart.Height - chartTop - marginBottom;
            int chartWidth = pnlChart.Width - marginLeft * 2;

            g.DrawLine(Pens.LightGray, marginLeft, chartTop + chartHeight, marginLeft + chartWidth, chartTop + chartHeight);

            int slotWidth = chartWidth / items.Count;
            int barWidth = Math.Min(42, slotWidth - 16);

            using (Brush barBrush = new SolidBrush(Color.FromArgb(139, 90, 43)))
            using (Font labelFont = new Font("Segoe UI", 8f))
            using (Font valFont = new Font("Segoe UI", 7.5f, FontStyle.Bold))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    int barHeight = (int)((items[i].Value / maxVal) * (chartHeight - 25));
                    if (barHeight < 4) barHeight = 4;

                    int x = marginLeft + i * slotWidth + (slotWidth - barWidth) / 2;
                    int y = chartTop + chartHeight - barHeight;

                    g.FillRectangle(barBrush, x, y, barWidth, barHeight);

                    string valText = (items[i].Value / 1000m).ToString("N0") + "k";
                    SizeF valSize = g.MeasureString(valText, valFont);
                    g.DrawString(valText, valFont, Brushes.DarkSlateGray, x + (barWidth - valSize.Width) / 2, y - 16);

                    SizeF dateSize = g.MeasureString(items[i].Key, labelFont);
                    g.DrawString(items[i].Key, labelFont, Brushes.Black, x + (barWidth - dateSize.Width) / 2, chartTop + chartHeight + 6);
                }
            }
        }

        private void BtnXuat_Click(object sender, EventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Filter = "CSV (*.csv)|*.csv";
            sfd.FileName = "BaoCaoDoanhThu_" + DateTime.Now.ToString("yyyyMMdd") + ".csv";

            if (sfd.ShowDialog() == DialogResult.OK)
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("BillId,TableId,CheckInTime,CheckOutTime,PaymentMethod,DiscountPercent,TotalAmount");

                for (int i = 0; i < dgv.Rows.Count; i++)
                {
                    string row = "";
                    for (int j = 0; j < dgv.Columns.Count; j++)
                        row += dgv.Rows[i].Cells[j].Value?.ToString() + ",";
                    sb.AppendLine(row.TrimEnd(','));
                }

                sb.AppendLine("Tong so don:," + soDon);
                sb.AppendLine("Tong doanh thu:," + tongTien);
                sb.AppendLine("Tong giam gia:," + tongGiamGia);

                File.WriteAllText(sfd.FileName, sb.ToString(), Encoding.UTF8);
                MessageBox.Show("Đã xuất file báo cáo CSV thành công!", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private bool ChooseShift(DateTime serverTime, out DateTime start, out DateTime end)
        {
            // Hiển thị và gửi cùng độ chính xác tới giây theo đồng hồ của SQL Server.
            end = new DateTime(serverTime.Ticks - serverTime.Ticks % TimeSpan.TicksPerSecond);
            start = end.Date;
            using (var dialog = new Form
            {
                Text = "Chốt ca toàn quán", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(455, 224), FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, BackColor = Color.White, Font = this.Font
            })
            {
                var hint = new Label
                {
                    Text = "Chọn giờ ca theo máy chủ. Chỉ tính hóa đơn đã thanh toán và đã đồng bộ trong khoảng này.",
                    Location = new Point(18, 16), Size = new Size(418, 46)
                };
                DateTimePicker AddTime(string label, DateTime value, int top)
                {
                    dialog.Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(18, top + 4) });
                    var picker = new DateTimePicker
                    {
                        Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy  HH:mm:ss",
                        Value = value, MaxDate = serverTime, Location = new Point(152, top), Width = 282
                    };
                    dialog.Controls.Add(picker);
                    return picker;
                }
                var from = AddTime("Bắt đầu", start, 68);
                var until = AddTime("Đến trước", end, 110);
                var cancel = new Button
                {
                    Text = "Quay lại", Location = new Point(110, 164), Size = new Size(106, 38),
                    DialogResult = DialogResult.Cancel
                };
                var send = new Button
                {
                    Text = "Gửi tổng kết vào chat", Location = new Point(226, 164), Size = new Size(208, 38),
                    BackColor = btnChotCa.BackColor, ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
                    DialogResult = DialogResult.OK, Enabled = from.Value < until.Value
                };
                from.ValueChanged += (s, e) => send.Enabled = from.Value < until.Value;
                until.ValueChanged += (s, e) => send.Enabled = from.Value < until.Value;
                dialog.Controls.AddRange(new Control[] { hint, cancel, send });
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                start = from.Value;
                end = until.Value;
                return true;
            }
        }

        private async void BtnChotCa_Click(object sender, EventArgs e)
        {
            if (this.IsDisposed) return;
            btnChotCa.Enabled = false;
            try
            {
                var clock = await NetworkClient.Instance.SendRequestAsync(MsgType.SHIFT_CLOCK_REQ);
                if (IsDisposed) return;
                if (!clock.Success) throw new ServerRequestException(clock);
                var serverTime = JsonConvert.DeserializeObject<DateTime>(clock.PayloadJson);
                if (!ChooseShift(serverTime, out DateTime start, out DateTime end)) return;
                var res = await NetworkClient.Instance.SendRequestAsync(MsgType.SHIFT_CLOSE_REQ, new
                {
                    ShiftStart = start,
                    ShiftEnd = end
                });

                if (this.IsDisposed) return;

                if (res == null || !res.Success)
                {
                    MessageBox.Show(res?.Message ?? "Không thể gửi lệnh chốt ca tới Server!", "Lỗi chốt ca", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                MessageBox.Show(res.Message, "Đã gửi tổng kết ca vào chat", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                if (!this.IsDisposed)
                    MessageBox.Show("Lỗi chốt ca: " + ex.Message);
            }
            finally
            {
                if (!btnChotCa.IsDisposed) btnChotCa.Enabled = true;
            }
        }

        private async void BtnHuy_Click(object sender, EventArgs e)
        {
            if (this.IsDisposed) return;
            btnHuy.Enabled = false;
            try
            {
                var res = await NetworkClient.Instance.SendRequestAsync(MsgType.GET_AUDIT_LOGS_REQ, new { });

                if (this.IsDisposed) return;

                if (res == null || !res.Success)
                {
                    MessageBox.Show(res?.Message ?? "Không thể tải nhật ký hủy món!", "Giám sát AuditLogs");
                    return;
                }

                List<AuditLogDTO> logs = string.IsNullOrWhiteSpace(res.PayloadJson)
                    ? new List<AuditLogDTO>()
                    : (JsonConvert.DeserializeObject<List<AuditLogDTO>>(res.PayloadJson) ?? new List<AuditLogDTO>());

                if (logs.Count == 0)
                {
                    MessageBox.Show("Chưa có thao tác hủy món hoặc cảnh báo nào được ghi nhận.", "Giám sát AuditLogs");
                    return;
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("NHẬT KÝ GIÁM SÁT HỦY MÓN / THAO TÁC GẦN NHẤT:\n");
                foreach (var r in logs)
                {
                    string timeText = r.CreatedAt != default(DateTime)
                        ? r.CreatedAt.ToString("HH:mm dd/MM")
                        : "--:--";
                    sb.AppendLine($"• [{timeText}] {r.ActionType}: {r.Description}");
                }

                MessageBox.Show(sb.ToString(), "Cảnh Báo Giám Sát Nội Bộ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                if (!this.IsDisposed)
                    MessageBox.Show("Lỗi kiểm tra nhật ký: " + ex.Message, "Giám sát nội bộ");
            }
            finally
            {
                if (!btnHuy.IsDisposed) btnHuy.Enabled = true;
            }
        }
    }
}
