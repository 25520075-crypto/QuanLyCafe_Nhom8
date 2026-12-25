// Run with scripts/test-offline.ps1. No database, WinForms or network connection required.
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Protocol;
using QuanLyCafe_Nhom8.Services;

internal sealed class OfflineOutboxTests
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "CafeOrders-" + Guid.NewGuid().ToString("N"));
    private string Carts => Path.Combine(directory, "offline_carts.json");
    private string Queue => Path.Combine(directory, "outbox_queue.json");
    private OfflineOutboxService Open() => new OfflineOutboxService(directory);
    private readonly TableDTO table = new TableDTO { TableId = 1, TableName = "Bàn 1", Status = "Trống" };
    private readonly ProductDTO coffee = new ProductDTO { ProductId = 3, ProductName = "Cà phê", Price = 20000 };

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private void DraftLifecycle()
    {
        var store = Open();
        var occupied = new TableDTO { TableId = 2, Status = "Có khách" };
        Reject<InvalidOperationException>(() => store.AddItem(occupied, coffee, 1, "A"));
        store.AddItem(table, coffee, 1, "A");
        var first = store.Drafts.Single();
        store.AddItem(table, coffee, 2, "A");
        var repriced = new ProductDTO { ProductId = coffee.ProductId, ProductName = coffee.ProductName, Price = 25000 };
        store.AddItem(table, repriced, 1, "B");
        var draft = Open().FindDraft(1);
        Check(draft.ClientTxId == first.ClientTxId && draft.CheckInTimeUtc == first.CheckInTimeUtc &&
            draft.CheckInTimeUtc.Kind == DateTimeKind.Utc, "Draft identity or check-in changed");
        Check(draft.Items.Count == 2 && draft.Items[0].Quantity == 3 && draft.Items[0].UnitPrice == 20000 &&
            draft.Items[1].UnitPrice == 25000, "Repricing modified an existing item");
        store.RemoveItem(1, 0);
        Check(Open().FindDraft(1).Items.Single().UnitPrice == 25000, "Wrong item removed");
        store.RemoveItem(1, 0);
        Check(Open().Drafts.Count == 0, "Empty draft persisted");
    }

    private void NoteRoundTrip()
    {
        var store = Open();
        store.AddItem(table, coffee, 1, "A", null);
        store.AddItem(table, coffee, 1, "A", "  ");
        store.AddItem(table, coffee, 1, "A", " Ít đá ");
        store.AddItem(table, coffee, 2, "A", "Ít đá");
        store.AddItem(table, coffee, 1, "A", "Không đường");
        Reject<ArgumentException>(() => store.AddItem(table, coffee, 1, "A", new string('x', 256)));
        var draft = Open().FindDraft(1);
        Check(draft.Items.Count == 3 && draft.Items[0].Quantity == 2 && draft.Items[1].Quantity == 3,
            "Only items with identical notes should merge");
        store.Checkout(draft.ClientTxId, "A", "Cash", 120000);
        var notes = Open().Pending.Single().Items.Select(i => i.Note);
        Check(notes.SequenceEqual(new[] { "", "Ít đá", "Không đường" }), "Notes lost on checkout");
    }

    private void CheckoutRecovery()
    {
        var store = Open();
        store.AddItem(table, coffee, 2, "A");
        var id = store.Drafts.Single().ClientTxId;
        var before = File.ReadAllBytes(Carts);
        Reject<InvalidOperationException>(() => store.Checkout(id, "B", "Cash", 20000));
        Reject<InvalidOperationException>(() => store.Checkout(id, " ", "Cash", 40000));
        Check(Open().Pending.Count == 0, "Rejected checkout queued");
        var otherWindow = Open();
        store.Checkout(id, "B", "Cash", 40000);
        File.WriteAllBytes(Carts, before); // Simulate a stop between queue commit and draft cleanup.
        Reject<InvalidOperationException>(() => otherWindow.AddItem(table, coffee, 1, "A"));
        store = Open();
        var paid = store.Pending.Single();
        Check(store.Drafts.Count == 0 && paid.ClientTxId == id && paid.StaffUsername == "B" &&
            paid.FinalAmount == 40000 && paid.PaymentMethod == "Cash", "Checkout lost or draft revived");
        store.Acknowledge(id, new OfflineSyncResponseDTO { ClientTxId = id, ServerBillId = 5 });
        Check(Open().Drafts.Count == 0 && Open().Pending.Count == 0, "Paid draft returned after ACK");
    }

    private void LegacyQueueAndAcknowledgements()
    {
        // Keep the existing wire format independent of any future changes to DTO serialization.
        const string legacy = @"[{""ClientTxId"":""3455edf2-63ad-485e-8b78-c9772c2bc940"",""TableId"":2,
            ""StaffUsername"":""A"",""FinalAmount"":15000,""PaymentMethod"":""Cash"",
            ""Items"":[{""ProductId"":1,""Quantity"":1,""UnitPrice"":15000}]}]";
        File.WriteAllText(Queue, legacy);
        var store = Open();
        var id = store.Pending.Single().ClientTxId;
        Check(id == Guid.Parse("3455edf2-63ad-485e-8b78-c9772c2bc940"), "Legacy transaction ID changed");
        store.AddItem(table, coffee, 1, "B");
        var next = store.Checkout(store.Drafts.Single().ClientTxId, "B", "Cash", 20000);
        var ack = new OfflineSyncResponseDTO { ClientTxId = next.ClientTxId, ServerBillId = 8 };
        Reject<InvalidOperationException>(() => store.Acknowledge(next.ClientTxId, ack));
        Reject<InvalidDataException>(() => store.Acknowledge(id, ack));
        Reject<InvalidDataException>(() => store.Acknowledge(id, null));
        Reject<InvalidDataException>(() => store.Acknowledge(id, new OfflineSyncResponseDTO { ClientTxId = id }));
        Check(Open().Pending.Select(x => x.ClientTxId).SequenceEqual(new[] { id, next.ClientTxId }), "FIFO broken");
        store.Acknowledge(id, new OfflineSyncResponseDTO { ClientTxId = id, ServerBillId = 7, IsDuplicate = true });
        Check(Open().Pending.Single().ClientTxId == next.ClientTxId, "Duplicate ACK lost another order");
    }

    private void CorruptQueue()
    {
        var store = Open();
        store.AddItem(table, coffee, 1, "A");
        var id = store.Drafts.Single().ClientTxId;
        File.WriteAllText(Queue, "[{");
        Reject<JsonException>(() => store.Checkout(id, "A", "Cash", 20000));
        Check(File.ReadAllText(Queue) == "[{" && store.FindDraft(1).ClientTxId == id, "Invalid data overwritten");
        File.WriteAllText(Queue, "[{}]");
        Reject<InvalidDataException>(() => Open());
    }

    private void ConcurrentEdits()
    {
        var first = Open();
        var stale = Open();
        first.AddItem(table, coffee, 1, "A");
        Reject<InvalidOperationException>(() => stale.AddItem(table, coffee, 2, "B"));
        using (File.Open(Path.Combine(directory, "orders.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Reject<IOException>(() => first.RemoveItem(1, 0));
        Check(Open().FindDraft(1).Items.Single().Quantity == 1, "Concurrent edit overwritten");
    }

    private static int Main()
    {
        var test = new OfflineOutboxTests();
        foreach (var run in new Action[] { test.DraftLifecycle, test.NoteRoundTrip, test.CheckoutRecovery, test.LegacyQueueAndAcknowledgements,
                                          test.CorruptQueue, test.ConcurrentEdits })
        {
            Directory.CreateDirectory(test.directory);
            try
            {
                run();
                Console.WriteLine("PASS " + run.Method.Name);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAIL " + run.Method.Name + ": " + ex);
                return 1;
            }
            finally
            {
                File.Delete(test.Queue);
                File.Delete(test.Carts);
                File.Delete(Path.Combine(test.directory, "orders.lock"));
                Directory.Delete(test.directory);
            }
        }
        return 0;
    }
}
