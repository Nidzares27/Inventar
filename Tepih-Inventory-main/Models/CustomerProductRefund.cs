using System.ComponentModel.DataAnnotations;

namespace Inventar.Models;

/// <summary>
/// Records a return that restores inventory without changing a historical sale.
/// </summary>
public class CustomerProductRefund
{
    public int Id { get; set; }

    public int TepihId { get; set; }

    [Required]
    [StringLength(50)]
    public string CustomerFullName { get; set; } = string.Empty;

    public DateTime ReturnedAt { get; set; }

    [Range(1, int.MaxValue)]
    public int Quantity { get; set; }

    [Range(0, double.MaxValue)]
    public decimal RefundAmount { get; set; }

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

    // Per-measure material is restored through the remaining-length calculation.
    public int? ConsumedLength { get; set; }

    public virtual Tepih Tepih { get; set; } = null!;
}
