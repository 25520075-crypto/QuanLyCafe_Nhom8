using System;
using System.Data;
using System.Linq;
using Protocol;

namespace QuanLyCafe_Nhom8.Services
{
    internal static class PosBillRules
    {
        public const string DraftStatus = "Chờ xác nhận";

        public static bool ReadyForCheckout(DataTable bill)
        {
            return bill != null && bill.Rows.Count > 0 && bill.Columns.Contains("Trạng thái") &&
                bill.Rows.Cast<DataRow>().All(row =>
                {
                    string status = Convert.ToString(row["Trạng thái"]).Trim();
                    return status == "Chờ pha chế" || status == "Đã phục vụ";
                });
        }

        // Hai bảng đều theo cấu trúc GetBillDetailsByTableAsync. Thứ tự hiển thị có thể đổi.
        public static bool SameBill(DataTable expected, DataTable actual, bool includeKitchenStatus = true)
        {
            if (expected == null || actual == null || expected.Rows.Count == 0 ||
                expected.Columns.Count != actual.Columns.Count ||
                expected.Rows.Count != actual.Rows.Count) return false;

            var before = expected.Rows.Cast<DataRow>().OrderBy(r => (int)r["BillDetailId"]);
            var after = actual.Rows.Cast<DataRow>().OrderBy(r => (int)r["BillDetailId"]);
            var fields = expected.Columns.Cast<DataColumn>()
                .Select(c => c.ColumnName)
                .Where(name => includeKitchenStatus || name != "Trạng thái").ToArray();
            return before.Zip(after, (a, b) => fields.All(name => Equals(a[name], b[name]))).All(equal => equal);
        }

        // Không mang giảm giá sang khách mới tại cùng bàn.
        public static bool HasApprovedItems(DataTable bill, int[] approvedIds)
        {
            return bill.Rows.Cast<DataRow>().Any(r => approvedIds.Contains((int)r["BillDetailId"]));
        }

        public static bool CanTransfer(TableDTO source, TableDTO target, bool move)
        {
            return source != null && target != null && source.TableId != target.TableId &&
                source.Status == "Có khách" && target.Status == (move ? "Trống" : "Có khách");
        }
    }
}
