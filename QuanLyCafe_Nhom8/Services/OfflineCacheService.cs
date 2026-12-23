using Newtonsoft.Json;
using Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace QuanLyCafe_Nhom8.Services
{
    public class OfflineCatalogSnapshot
    {
        public DateTime SavedAtUtc { get; set; }
        public List<TableDTO> Tables { get; set; } = new List<TableDTO>();
        public List<ProductDTO> Products { get; set; } = new List<ProductDTO>();
    }

    public static class OfflineCacheService
    {
        private static readonly object _fileLock = new object();

        public static string StorageDirectory
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CoffeeFefa_Offline");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string CacheFilePath => Path.Combine(StorageDirectory, "catalog_cache.json");

        public static void Save(List<TableDTO> tables, List<ProductDTO> products)
        {
            lock (_fileLock)
            {
                try
                {
                    OfflineCatalogSnapshot snapshot = new OfflineCatalogSnapshot
                    {
                        SavedAtUtc = DateTime.UtcNow,
                        Tables = tables ?? new List<TableDTO>(),
                        Products = products ?? new List<ProductDTO>()
                    };

                    string json = JsonConvert.SerializeObject(snapshot, Formatting.Indented);
                    string tmpPath = CacheFilePath + ".tmp";
                    File.WriteAllText(tmpPath, json, Encoding.UTF8);
                    File.Copy(tmpPath, CacheFilePath, true);
                    File.Delete(tmpPath);
                }
                catch { }
            }
        }

        public static OfflineCatalogSnapshot Load()
        {
            lock (_fileLock)
            {
                try
                {
                    if (!File.Exists(CacheFilePath)) return new OfflineCatalogSnapshot();
                    string json = File.ReadAllText(CacheFilePath, Encoding.UTF8);
                    return JsonConvert.DeserializeObject<OfflineCatalogSnapshot>(json) ?? new OfflineCatalogSnapshot();
                }
                catch
                {
                    return new OfflineCatalogSnapshot();
                }
            }
        }
    }
}