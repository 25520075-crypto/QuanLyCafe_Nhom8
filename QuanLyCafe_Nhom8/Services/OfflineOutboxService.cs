using Newtonsoft.Json;
using Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace QuanLyCafe_Nhom8.Services
{
    public static class OfflineOutboxService
    {
        private static readonly object _fileLock = new object();

        public static string OutboxFilePath => Path.Combine(OfflineCacheService.StorageDirectory, "outbox_queue.json");

        public static List<OfflineBillSyncDTO> LoadAll()
        {
            lock (_fileLock)
            {
                try
                {
                    if (!File.Exists(OutboxFilePath)) return new List<OfflineBillSyncDTO>();
                    string json = File.ReadAllText(OutboxFilePath, Encoding.UTF8);
                    return JsonConvert.DeserializeObject<List<OfflineBillSyncDTO>>(json) ?? new List<OfflineBillSyncDTO>();
                }
                catch
                {
                    return new List<OfflineBillSyncDTO>();
                }
            }
        }

        public static int GetPendingCount() => LoadAll().Count;

        public static void Enqueue(OfflineBillSyncDTO tx)
        {
            if (tx == null) throw new ArgumentNullException(nameof(tx));
            if (tx.ClientTxId == Guid.Empty) tx.ClientTxId = Guid.NewGuid();

            lock (_fileLock)
            {
                List<OfflineBillSyncDTO> queue = LoadAll();
                if (!queue.Any(x => x.ClientTxId == tx.ClientTxId))
                {
                    queue.Add(tx);
                    SaveAll(queue);
                }
            }
        }

        public static void RemoveById(Guid clientTxId)
        {
            lock (_fileLock)
            {
                List<OfflineBillSyncDTO> queue = LoadAll();
                if (queue.RemoveAll(x => x.ClientTxId == clientTxId) > 0)
                {
                    SaveAll(queue);
                }
            }
        }

        private static void SaveAll(List<OfflineBillSyncDTO> queue)
        {
            if (queue == null || queue.Count == 0)
            {
                if (File.Exists(OutboxFilePath)) File.Delete(OutboxFilePath);
                return;
            }

            string json = JsonConvert.SerializeObject(queue, Formatting.Indented);
            string tmpPath = OutboxFilePath + ".tmp";
            File.WriteAllText(tmpPath, json, Encoding.UTF8);
            File.Copy(tmpPath, OutboxFilePath, true);
            File.Delete(tmpPath);
        }
    }
}