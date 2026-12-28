using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace QuanLyCafe_Nhom8.Services
{
    // Giỏ đang phục vụ và hóa đơn đã thu tiền là hai trạng thái riêng.
    // Mỗi giỏ giữ nguyên ClientTxId từ lúc thêm món đầu tiên đến khi nhận xác nhận.
    internal sealed class OfflineOutboxService
    {
        private readonly string _directory;
        private string DraftPath => Path.Combine(_directory, "offline_carts.json");
        private string QueuePath => Path.Combine(_directory, "outbox_queue.json");

        public IReadOnlyList<OfflineBillSyncDTO> Drafts { get; private set; }
        public IReadOnlyList<OfflineBillSyncDTO> Pending { get; private set; }

        public OfflineOutboxService(string directory)
        {
            _directory = directory;
            using (LockFiles())
            {
                var queue = ReadOrders(QueuePath);
                var drafts = ReadOrders(DraftPath);
                // Máy có thể tắt sau khi ghi hàng đợi nhưng trước khi xóa giỏ.
                if (drafts.RemoveAll(d => queue.Any(q => q.ClientTxId == d.ClientTxId)) > 0)
                    SaveJson(DraftPath, drafts);
                if (drafts.GroupBy(d => d.TableId).Any(group => group.Count() > 1))
                    throw new InvalidDataException("Có nhiều giỏ ngoại tuyến cho cùng một bàn.");
                Drafts = drafts;
                Pending = queue;
            }
        }

        public OfflineBillSyncDTO FindDraft(int tableId) => Drafts.FirstOrDefault(d => d.TableId == tableId);

        public void AddItem(TableDTO table, ProductDTO product, int quantity, string username, string note = "")
        {
            note = (note ?? "").Trim();
            if (note.Length > 255) throw new ArgumentException("Ghi chú tối đa 255 ký tự.");
            if (quantity < 1) throw new ArgumentOutOfRangeException(nameof(quantity));
            using (LockFiles())
            {
                var drafts = ReadCurrentDrafts();
                var draft = drafts.FirstOrDefault(d => d.TableId == table.TableId);
                if (draft == null)
                {
                    if (table.Status != "Trống")
                        throw new InvalidOperationException("Bàn đã có khách hoặc chưa rõ trạng thái. Hãy chọn bàn trống.");
                    draft = new OfflineBillSyncDTO
                    {
                        ClientTxId = Guid.NewGuid(),
                        TableId = table.TableId,
                        TableName = table.TableName,
                        CheckInTimeUtc = DateTime.UtcNow,
                        StaffUsername = username
                    };
                    drafts.Add(draft);
                }

                var item = draft.Items.FirstOrDefault(i => i.ProductId == product.ProductId &&
                    i.UnitPrice == product.Price && (i.Note ?? "") == note);
                if (item == null)
                {
                    draft.Items.Add(new OfflineBillItemDTO
                    {
                        ProductId = product.ProductId, ProductName = product.ProductName,
                        UnitPrice = product.Price, Quantity = quantity, Note = note
                    });
                }
                else
                {
                    item.Quantity = checked(item.Quantity + quantity);
                }
                SaveJson(DraftPath, drafts);
                Drafts = drafts;
            }
        }

        public void RemoveItem(int tableId, int itemIndex, int quantity, int expectedQuantity)
        {
            if (quantity < 1 || quantity > expectedQuantity)
                throw new ArgumentOutOfRangeException(nameof(quantity), "Số lượng hủy không hợp lệ.");

            using (LockFiles())
            {
                var drafts = ReadCurrentDrafts();
                var draft = drafts.FirstOrDefault(d => d.TableId == tableId);
                if (draft == null || itemIndex < 0 || itemIndex >= draft.Items.Count ||
                    draft.Items[itemIndex].Quantity != expectedQuantity)
                    throw new InvalidOperationException("Món đã thay đổi. Hãy kiểm tra lại giỏ trước khi hủy.");

                if (quantity == expectedQuantity)
                    draft.Items.RemoveAt(itemIndex);
                else
                    draft.Items[itemIndex].Quantity -= quantity;
                if (draft.Items.Count == 0) drafts.Remove(draft);
                SaveJson(DraftPath, drafts);
                Drafts = drafts;
            }
        }

        public OfflineBillSyncDTO Checkout(Guid draftId, string username, string method, decimal expectedTotal)
        {
            using (LockFiles())
            {
                var queue = ReadOrders(QueuePath);
                var drafts = ReadCurrentDrafts(queue);
                var tx = drafts.Single(d => d.ClientTxId == draftId);
                decimal total = tx.Items.Sum(i => i.Quantity * i.UnitPrice);
                if (total <= 0 || total != expectedTotal || string.IsNullOrWhiteSpace(username))
                    throw new InvalidOperationException("Kiểm tra lại số tiền và tài khoản thu ngân.");

                tx.StaffUsername = username;
                tx.PaymentMethod = method;
                tx.CheckOutTimeUtc = DateTime.UtcNow;
                tx.FinalAmount = total;
                queue.Add(tx);
                SaveJson(QueuePath, queue);
                Pending = queue;
                drafts.Remove(tx);
                Drafts = drafts;

                // Đã lưu tiền thành công. Nếu chưa dọn được giỏ, xử lý lại trước khi bỏ mã khỏi hàng đợi.
                try { SaveJson(DraftPath, drafts); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return tx;
            }
        }

        public void Acknowledge(Guid sentId, OfflineSyncResponseDTO response)
        {
            if (response == null || response.ClientTxId != sentId || response.ServerBillId <= 0)
                throw new InvalidDataException("Máy chủ chưa xác nhận đúng mã giao dịch và mã hóa đơn.");

            using (LockFiles())
            {
                var queue = ReadOrders(QueuePath);
                if (queue.Count == 0 || queue[0].ClientTxId != sentId)
                    throw new InvalidOperationException("Hàng đợi đã thay đổi. Hãy tải lại trước khi đồng bộ.");

                var drafts = ReadOrders(DraftPath);
                if (drafts.RemoveAll(d => d.ClientTxId == sentId) > 0)
                    SaveJson(DraftPath, drafts);
                queue.RemoveAt(0);
                SaveJson(QueuePath, queue);
                Pending = queue;
            }
        }

        private FileStream LockFiles() => File.Open(Path.Combine(_directory, "orders.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        // Chỉ cập nhật giao diện sau khi ghi thành công, không ghi đè giỏ đã đổi ở cửa sổ khác.
        private List<OfflineBillSyncDTO> ReadCurrentDrafts(List<OfflineBillSyncDTO> queue = null)
        {
            var drafts = ReadOrders(DraftPath);
            if (!JToken.DeepEquals(JToken.FromObject(drafts), JToken.FromObject(Drafts)))
                throw new InvalidOperationException("Giỏ trên máy đã thay đổi. Hãy tải lại trước khi thao tác.");
            // Một cửa sổ khác có thể đã ghi hóa đơn nhưng chưa kịp xóa giỏ.
            if (drafts.Count > 0 && (queue ?? ReadOrders(QueuePath)).Any(q => drafts.Any(d => d.ClientTxId == q.ClientTxId)))
                throw new InvalidOperationException("Hóa đơn đã lưu. Vui lòng tải lại dữ liệu ngoại tuyến.");
            return drafts;
        }

        private static List<OfflineBillSyncDTO> ReadOrders(string path)
        {
            string json;
            try { json = File.ReadAllText(path, Encoding.UTF8); }
            catch (FileNotFoundException) { return new List<OfflineBillSyncDTO>(); }

            // DTO tự sinh mã mặc định, vì thế phải kiểm tra mã thực sự có trên đĩa.
            var data = JArray.Parse(json);
            var ids = new HashSet<Guid>();
            foreach (var entry in data)
            {
                if (!(entry is JObject obj) || !Guid.TryParse((string)obj["ClientTxId"], out Guid id)
                    || id == Guid.Empty || !ids.Add(id))
                    throw new InvalidDataException($"Mã giao dịch thiếu hoặc bị trùng trong {Path.GetFileName(path)}.");
            }
            var orders = data.ToObject<List<OfflineBillSyncDTO>>();
            if (orders.Any(o => o.TableId <= 0 || o.Items == null || o.Items.Count == 0 ||
                o.Items.Any(i => i == null || i.ProductId <= 0 || i.Quantity <= 0 || i.UnitPrice < 0)))
                throw new InvalidDataException($"Dữ liệu không hợp lệ trong {Path.GetFileName(path)}.");
            return orders;
        }

        internal static void SaveJson(string path, object data)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, Formatting.Indented));
                using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
    }
}
