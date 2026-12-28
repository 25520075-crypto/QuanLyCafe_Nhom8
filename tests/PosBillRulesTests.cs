using System;
using System.Data;
using Protocol;
using QuanLyCafe_Nhom8.Services;

public static class PosBillRulesTests
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static DataTable Bill()
    {
        var table = new DataTable();
        table.Columns.Add("BillDetailId", typeof(int));
        table.Columns.Add("SL", typeof(int));
        table.Columns.Add("Đơn giá", typeof(decimal));
        table.Columns.Add("Trạng thái", typeof(string));
        table.Columns.Add("Ghi chú", typeof(string));
        table.Columns.Add("BillId", typeof(int));
        table.Rows.Add(1, 1, 25000m, "Chờ pha chế", "Ít đá", 12);
        table.Rows.Add(2, 2, 20000m, "Đã phục vụ", "Chờ xác nhận", 12);
        return table;
    }

    public static void Run()
    {
        var bill = Bill();
        Check(PosBillRules.ReadyForCheckout(bill), "Note text is not a kitchen status");
        Check(!PosBillRules.ReadyForCheckout(bill.Clone()), "Empty bill");
        foreach (string status in new[] { "Chờ xác nhận", "", "Lưu tạm (Offline)", "Unknown" })
        {
            var mixed = Bill();
            mixed.Rows[1]["Trạng thái"] = status;
            Check(!PosBillRules.ReadyForCheckout(mixed), "Allowed checkout with " + status);
        }
        Console.WriteLine("PASS KitchenStatusBeforeOnlineCheckout");

        var reversed = bill.Clone();
        reversed.ImportRow(bill.Rows[1]);
        reversed.ImportRow(bill.Rows[0]);
        Check(PosBillRules.SameBill(bill, reversed), "Sorting must not change the bill");
        Check(!PosBillRules.SameBill(bill, bill.Clone()), "Other cashier already collected payment");
        var offline = bill.Copy();
        offline.Columns.Remove("BillId");
        Check(!PosBillRules.SameBill(bill, offline) && !PosBillRules.SameBill(offline, bill),
            "Switching between local and online bills must invalidate confirmation");
        foreach (DataColumn col in bill.Columns)
        {
            var modified = Bill();
            modified.Rows[0][col.ColumnName] = col.DataType == typeof(string) ? (object)"Changed" : 99;
            Check(!PosBillRules.SameBill(bill, modified), "Missed change to " + col.ColumnName);
        }
        Console.WriteLine("PASS ChangedBillDuringApproval");

        var served = Bill();
        served.Rows[0]["Trạng thái"] = "Đã phục vụ";
        Check(PosBillRules.SameBill(bill, served, includeKitchenStatus: false), "KDS should not invalidate a receipt");
        Check(!PosBillRules.SameBill(bill, served), "Removal still needs the current kitchen status");
        served.Rows[0]["SL"] = 2;
        Check(!PosBillRules.SameBill(bill, served, includeKitchenStatus: false), "Changed quantity on receipt");
        Check(PosBillRules.HasApprovedItems(bill, new[] { 1 }), "Existing approved bill");
        Check(!PosBillRules.HasApprovedItems(bill, new[] { 4, 5 }), "Discount for previous customer");
        Console.WriteLine("PASS ReceiptAndDiscountLifetime");

        var source = new TableDTO { TableId = 1, Status = "Có khách" };
        var target = new TableDTO { TableId = 2, Status = "Trống" };
        Check(PosBillRules.CanTransfer(source, target, true), "Valid move");
        Check(!PosBillRules.CanTransfer(source, target, false), "Merge into empty table");
        target.Status = "Có khách";
        Check(!PosBillRules.CanTransfer(source, target, true), "Target no longer empty");
        Check(PosBillRules.CanTransfer(source, target, false), "Valid merge");
        Check(!PosBillRules.CanTransfer(source, source, false), "Merge into self");
        source.Status = "Trống";
        Check(!PosBillRules.CanTransfer(source, target, false), "Source no longer occupied");
        Check(!PosBillRules.CanTransfer(target, null, true), "Target removed");
        Console.WriteLine("PASS RecheckTableTransfer");
    }
}
