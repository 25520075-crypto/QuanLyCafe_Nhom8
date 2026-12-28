using System;
using System.Collections.Generic;

namespace Protocol
{
    public class UserDTO
    {
        public int UserId { get; set; }
        public int DisplayOrderId { get; set; } // Mã NV hiển thị (1, 2, 3...)
        public string Username { get; set; }
        public string FullName { get; set; }
        public string Role { get; set; }
        public bool IsActive { get; set; }
        public string Email { get; set; }
    }
    public class CategoryDTO
    {
        public int CategoryId { get; set; }
        public string CategoryName { get; set; }
    }

    public class TableDTO
    {
        public int TableId { get; set; }
        public string TableName { get; set; }
        public string Status { get; set; }
    }

    public class ProductDTO
    {
        public int STT { get; set; }
        public int ProductId { get; set; }
        public int CategoryId { get; set; }
        public string CategoryName { get; set; }
        public string ProductName { get; set; }
        public decimal Price { get; set; }
        public bool IsActive { get; set; }
        public string ImagePath { get; set; }
    }

    public class OrderItemDTO
    {
        public int BillId { get; set; }
        public int BillDetailId { get; set; }
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal SubTotal => Quantity * UnitPrice;
        public string KitchenStatus { get; set; }
        public string Note { get; set; } = ""; // [MỚI] Ghi chú món (ít đường/đá...)
    }

    public class RemoveQuantityRequestDTO
    {
        public int TableId { get; set; }
        public int BillDetailId { get; set; }
        public int Quantity { get; set; }
        public int ExpectedQuantity { get; set; }
        public string KitchenStatus { get; set; }
    }

    public class KitchenItemDTO
    {
        public int BillDetailId { get; set; }
        public string TableName { get; set; }
        public string ProductName { get; set; }
        public int Quantity { get; set; }
        public string OrderTime { get; set; }
        public string KitchenStatus { get; set; }
        public string Note { get; set; } = ""; // [MỚI] Hiển thị ghi chú trên KDS
    }

    public class BillStatDTO
    {
        public int BillId { get; set; }
        public int TableId { get; set; }
        public DateTime CheckInTime { get; set; }
        public DateTime? CheckOutTime { get; set; }
        public string PaymentMethod { get; set; }
        public int DiscountPercent { get; set; }
        public decimal TotalAmount { get; set; }
    }

    // Các gói phản hồi thay thế tham số out của bản cục bộ
    public class ManagerVerifyResponseDTO
    {
        public bool IsApproved { get; set; }
        public string ManagerFullName { get; set; }
    }

    public static class BillTotals
    {
        // Thống nhất số đồng trên POS, mã QR, phản hồi thanh toán và cột DECIMAL(18,0).
        public static decimal AfterDiscount(decimal subtotal, int percent) =>
            Math.Round(subtotal - subtotal * percent / 100m, 0, MidpointRounding.AwayFromZero);
    }

    public class CheckoutRequestDTO
    {
        public int TableId { get; set; }
        public int BillId { get; set; }
        public int DiscountPercent { get; set; }
        public string PaymentMethod { get; set; } = "Tiền mặt";
        public List<CheckoutItemDTO> ExpectedItems { get; set; }
    }

    public class CheckoutItemDTO
    {
        public int BillDetailId { get; set; }
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
    }

    public class CheckoutResponseDTO
    {
        public bool IsSuccess { get; set; }
        public int TableId { get; set; }
        public decimal FinalAmount { get; set; }
    }

    public class QrResponseDTO
    {
        public string Base64Png { get; set; }
    }

    // ==================== [MỚI] CÁC DTO MỞ RỘNG GIAI ĐOẠN 5 ====================

    public class AuditLogDTO
    {
        public int LogId { get; set; }
        public string ActionType { get; set; }
        public string Description { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class OfflineBillItemDTO
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; }
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public string Note { get; set; } = "";
    }

    public class OfflineBillSyncDTO
    {
        // Chỉ cấp mã lúc mở giỏ, không tự sinh mã khi đọc gói tin thiếu dữ liệu.
        public Guid ClientTxId { get; set; }
        public int TableId { get; set; }
        public string TableName { get; set; }
        public DateTime CheckInTimeUtc { get; set; }
        public DateTime CheckOutTimeUtc { get; set; }
        public int DiscountPercent { get; set; }
        public string PaymentMethod { get; set; }
        public decimal FinalAmount { get; set; }
        public string StaffUsername { get; set; }
        public List<OfflineBillItemDTO> Items { get; set; } = new List<OfflineBillItemDTO>();
    }

    public class OfflineSyncResponseDTO
    {
        public Guid ClientTxId { get; set; }
        public bool IsDuplicate { get; set; }
        public bool HasConflict { get; set; }
        public int ServerBillId { get; set; }
        public string Message { get; set; } = "";
    }
}
