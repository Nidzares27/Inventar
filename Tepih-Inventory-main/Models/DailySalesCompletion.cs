using System.ComponentModel.DataAnnotations;

namespace Inventar.Models;

public sealed class DailySalesCompletion
{
    public int Id { get; set; }

    [Required]
    [StringLength(50)]
    public string CustomerFullName { get; set; } = string.Empty;

    // This is always stored at midnight and is used only while it is today's date.
    public DateTime SaleDate { get; set; }

    // Keeps the last selected sale for audit/history. Completion membership is defined
    // by Prodaja.DailySalesCompletionId, so multiple warehouse/type slices may share it.
    public int CompletedThroughSaleId { get; set; }

    public DateTime CompletedUtc { get; set; }

    public ICollection<Prodaja> Sales { get; set; } = new List<Prodaja>();
}
