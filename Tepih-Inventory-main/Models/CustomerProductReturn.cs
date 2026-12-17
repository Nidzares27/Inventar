using System.ComponentModel.DataAnnotations;

namespace Inventar.Models;

/// <summary>
/// Immutable audit history for a completed product return. It intentionally stores product
/// snapshots because a return can reduce or delete its original sale afterwards.
/// </summary>
public sealed class CustomerProductReturn
{
    public int Id { get; set; }

    public Guid ReturnBatchId { get; set; }

    // Direct-sale products can be removed after a return, so this reference is informational.
    public int? TepihId { get; set; }

    // The source sale may no longer exist after a full return, so this is not a foreign key.
    public int? SourceSaleId { get; set; }

    public DateTime? SourceSaleTime { get; set; }

    // An independent return creates this refund row. Keeping its id lets an undo remove the
    // corresponding balance-sheet adjustment as well as restore stock.
    public int? CustomerProductRefundId { get; set; }

    public CustomerProductRefund? CustomerProductRefund { get; set; }

    public bool IsIndependentRefund { get; set; }

    [Required]
    [StringLength(50)]
    public string CustomerFullName { get; set; } = string.Empty;

    public DateTime ReturnedAt { get; set; }

    [StringLength(100)]
    public string? ReturnedBy { get; set; }

    [Range(1, int.MaxValue)]
    public int Quantity { get; set; }

    [Range(0, double.MaxValue)]
    public decimal ReturnedValue { get; set; }

    [Range(0, double.MaxValue)]
    public decimal Price { get; set; }

    [Range(0, 100)]
    public decimal Rabat { get; set; }

    [StringLength(20)]
    public string? Warehouse { get; set; }

    [StringLength(20)]
    public string ProductNumber { get; set; } = string.Empty;

    [StringLength(50)]
    public string ProductName { get; set; } = string.Empty;

    [StringLength(30)]
    public string ProductModel { get; set; } = string.Empty;

    [StringLength(40)]
    public string ProductColor { get; set; } = string.Empty;

    public bool PerM2 { get; set; }

    public bool PoMjeri { get; set; }

    public int? Width { get; set; }

    public int? Length { get; set; }

    public int? ConsumedLength { get; set; }

    // A full return can remove its source sale, so retain the original line and sack allocation
    // snapshots needed to safely put that line back when an administrator undoes the return.
    public string? SourceSaleSnapshotJson { get; set; }

    public string? ReturnedDzakAllocationsJson { get; set; }

    public bool IsUndone { get; set; }

    public DateTime? UndoneAt { get; set; }

    [StringLength(100)]
    public string? UndoneBy { get; set; }
}
