using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Media;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using QRCoder;

namespace QuanLyCafe_Nhom8.Services
{
    public class ApiRequest
    {
        public string accountNo { get; set; }
        public string accountName { get; set; }
        public int acqId { get; set; }
        public long amount { get; set; }
        public string addInfo { get; set; }
        public string format { get; set; }
        public string template { get; set; }
    }

    public static class SmartPaymentService
    {
        // Thông tin tài khoản Vietcombank chính chủ
        public static string BankId = "970436";
        public static int AcqId = 970436;
        public static string BankShortName = "Vietcombank";
        public static string AccountNo = "9942886521";
        public static string AccountName = "NGUYEN HOANG DUY ANH";
        public static string Template = "compact2";

        // Ưu tiên gọi VietQR API v2 (Online); nếu mất mạng hoặc lỗi API tự sinh mã VietQR Napas247 thật (Offline)
        public static Bitmap GetQrBitmap(decimal amount, string tableName)
        {
            long roundedAmount = Convert.ToInt64(Math.Round(amount));
            string cleanTable = string.IsNullOrWhiteSpace(tableName) ? "Ban Cafe" : tableName.Trim();
            string cleanInfo = SanitizeTransferDescription($"Thanh toan {cleanTable}");

            try
            {
                ServicePointManager.Expect100Continue = true;
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;

                string jsonRequest = "{"
                    + $"\"accountNo\":\"{AccountNo}\","
                    + $"\"accountName\":\"{AccountName}\","
                    + $"\"acqId\":{AcqId},"
                    + $"\"amount\":{roundedAmount},"
                    + $"\"addInfo\":\"{cleanInfo}\","
                    + $"\"format\":\"text\","
                    + $"\"template\":\"{Template}\""
                    + "}";

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://api.vietqr.io/v2/generate");
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Timeout = 4000; // Timeout nhanh 4 giây để rớt mạng không chờ lâu

                byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonRequest);
                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(bodyBytes, 0, bodyBytes.Length);
                }

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string jsonResponse = reader.ReadToEnd();
                    Match m = Regex.Match(jsonResponse, "data:image/[^;]+;base64,([^\"]+)");
                    if (m.Success)
                    {
                        byte[] imgBytes = Convert.FromBase64String(m.Groups[1].Value);
                        using (MemoryStream ms = new MemoryStream(imgBytes))
                        using (Image img = Image.FromStream(ms))
                        {
                            return new Bitmap(img);
                        }
                    }
                }
            }
            catch
            {
                // Mất Internet hoặc VietQR API lỗi -> chuyển ngay sang nhánh Offline bên dưới
            }

            return RenderLocalQr(roundedAmount, cleanInfo);
        }

        public static Bitmap GetOfflineQrBitmap(decimal amount, string tableName)
        {
            string table = string.IsNullOrWhiteSpace(tableName) ? "Ban Cafe" : tableName.Trim();
            return RenderLocalQr(Convert.ToInt64(Math.Round(amount)), SanitizeTransferDescription($"Thanh toan {table}"));
        }

        private static Bitmap RenderLocalQr(long roundedAmount, string cleanInfo)
        {
            string emvPayload = BuildNapas247Payload(roundedAmount, cleanInfo);
            using (Bitmap realQr = GenerateRealQrBitmap(emvPayload))
            {
                return DrawVietcombankCard(realQr, roundedAmount, cleanInfo);
            }
        }

        // Sinh ảnh mã QR chuẩn từ chuỗi Napas247 EMVCo bằng thư viện QRCoder
        private static Bitmap GenerateRealQrBitmap(string emvPayload)
        {
            using (QRCodeGenerator qrGenerator = new QRCodeGenerator())
            using (QRCodeData qrCodeData = qrGenerator.CreateQrCode(emvPayload, QRCodeGenerator.ECCLevel.M))
            using (QRCode qrCode = new QRCode(qrCodeData))
            {
                return qrCode.GetGraphic(10);
            }
        }

        // Tự lắp chuỗi chuẩn Napas247 EMVCo + CRC16-CCITT (quét được trên mọi app ngân hàng VN)
        private static string BuildNapas247Payload(long amount, string description)
        {
            string accField = $"0006{BankId}01{AccountNo.Length:D2}{AccountNo}";
            string serviceField = $"0010A00000072701{accField.Length:D2}{accField}0208QRIBFTTA";
            string merchantTag38 = $"38{serviceField.Length:D2}{serviceField}";

            string pointOfInitiation = amount > 0 ? "12" : "11"; // 12 = QR động có sẵn tiền, 11 = QR tĩnh
            string amountStr = amount.ToString();
            string amountTag54 = amount > 0 ? $"54{amountStr.Length:D2}{amountStr}" : "";

            string cleanDesc = SanitizeTransferDescription(description);
            string addDataTag62 = "";
            if (!string.IsNullOrEmpty(cleanDesc))
            {
                string subTag08 = $"08{cleanDesc.Length:D2}{cleanDesc}";
                addDataTag62 = $"62{subTag08.Length:D2}{subTag08}";
            }

            string rawPayload = $"0002010102{pointOfInitiation}{merchantTag38}5303704{amountTag54}5802VN{addDataTag62}6304";
            string crc = ComputeCrc16Ccitt(rawPayload);
            return rawPayload + crc;
        }

        private static string ComputeCrc16Ccitt(string input)
        {
            ushort crc = 0xFFFF;
            byte[] bytes = Encoding.ASCII.GetBytes(input);
            foreach (byte b in bytes)
            {
                crc ^= (ushort)(b << 8);
                for (int i = 0; i < 8; i++)
                {
                    if ((crc & 0x8000) != 0)
                        crc = (ushort)((crc << 1) ^ 0x1021);
                    else
                        crc <<= 1;
                }
            }
            return crc.ToString("X4");
        }

        // Bỏ dấu tiếng Việt và ký tự đặc biệt để độ dài ASCII khớp tuyệt đối chuẩn EMVCo (tối đa 25 ký tự)
        private static string SanitizeTransferDescription(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "Thanh toan";

            string normalized = text.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder();
            foreach (char c in normalized)
            {
                UnicodeCategory uc = CharUnicodeInfo.GetUnicodeCategory(c);
                if (uc != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(c);
                }
            }

            string noAccent = sb.ToString().Normalize(NormalizationForm.FormC).Replace('đ', 'd').Replace('Đ', 'D');
            string asciiOnly = Regex.Replace(noAccent, @"[^A-Za-z0-9 ]", "").Trim();
            asciiOnly = Regex.Replace(asciiOnly, @"\s+", " ");

            if (asciiOnly.Length > 25) asciiOnly = asciiOnly.Substring(0, 25).Trim();
            return string.IsNullOrEmpty(asciiOnly) ? "Thanh toan" : asciiOnly;
        }

        // Vẽ khung thẻ Vietcombank kèm ảnh QR thật (dùng NearestNeighbor giữ điểm ảnh QR sắc nét, dễ quét)
        private static Bitmap DrawVietcombankCard(Image qrImage, long amount, string note)
        {
            Bitmap bmp = new Bitmap(360, 480);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.FromArgb(242, 249, 235));

                using (SolidBrush cardBrush = new SolidBrush(Color.White))
                {
                    g.FillRectangle(cardBrush, 18, 18, 324, 444);
                }

                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center };
                using (Font fBank = new Font("Segoe UI", 15, FontStyle.Bold))
                using (SolidBrush brGreen = new SolidBrush(Color.FromArgb(0, 107, 63)))
                {
                    g.DrawString("Vietcombank", fBank, brGreen, new RectangleF(0, 26, 360, 32), sf);
                }

                if (qrImage != null)
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(qrImage, new Rectangle(55, 64, 250, 250));
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                }

                using (Font fSub = new Font("Segoe UI", 9.5f, FontStyle.Bold))
                using (SolidBrush brRed = new SolidBrush(Color.FromArgb(192, 57, 43)))
                {
                    g.DrawString("VIETQR - NAPAS 247 (OFFLINE)", fSub, brRed, new RectangleF(0, 322, 360, 22), sf);
                }

                using (Font fName = new Font("Segoe UI", 11, FontStyle.Bold))
                using (Font fAcc = new Font("Segoe UI", 10.5f, FontStyle.Regular))
                using (Font fNote = new Font("Segoe UI", 9f, FontStyle.Italic))
                using (SolidBrush brDark = new SolidBrush(Color.FromArgb(30, 30, 30)))
                using (SolidBrush brGray = new SolidBrush(Color.DimGray))
                {
                    g.DrawString(AccountName, fName, brDark, new RectangleF(0, 350, 360, 24), sf);
                    g.DrawString($"STK: {AccountNo}", fAcc, brDark, new RectangleF(0, 375, 360, 22), sf);
                    if (amount > 0)
                    {
                        g.DrawString($"Số tiền: {amount:N0} VNĐ", fName, brDark, new RectangleF(0, 400, 360, 24), sf);
                    }
                    g.DrawString($"ND: {note}", fNote, brGray, new RectangleF(0, 428, 360, 22), sf);
                }
            }
            return bmp;
        }

        public static void PlaySuccessSound()
        {
            SystemSounds.Asterisk.Play();
        }
    }
}