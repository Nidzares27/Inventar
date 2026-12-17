using System.ComponentModel.DataAnnotations;

namespace Inventar.Models;

public class WarehouseProductPurchasePrice
{
    public int Id { get; set; }

    [Required]
    [StringLength(20)]
    public string Warehouse { get; set; } = string.Empty;

    [Required]
    [StringLength(20)]
    public string ProductNumber { get; set; } = string.Empty;

    [Required]
    [StringLength(50)]
    public string ProductName { get; set; } = string.Empty;

    [Range(0, double.MaxValue)]
    public decimal PurchasePrice { get; set; }

    [Timestamp]
    public byte[]? RowVersion { get; set; }
}
