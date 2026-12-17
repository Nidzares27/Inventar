using System.ComponentModel.DataAnnotations;

namespace Inventar.Models;

public sealed class PurchaseSubmission
{
    public int Id { get; set; }

    [Required]
    [StringLength(32)]
    public string Token { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }

    public bool IsReservation { get; set; }
}
