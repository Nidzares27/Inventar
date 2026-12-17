using System.ComponentModel.DataAnnotations;

namespace Inventar.Models
{
    public class AdminNotification
    {
        public int Id { get; set; }

        [Required]
        [StringLength(160)]
        public string NotificationKey { get; set; } = string.Empty;

        [Required]
        [StringLength(40)]
        public string Type { get; set; } = string.Empty;

        public int? TepihId { get; set; }

        public int? ProdajaId { get; set; }

        [StringLength(50)]
        public string? CustomerFullName { get; set; }

        public DateTime? SaleTime { get; set; }

        [StringLength(50)]
        public string? ProductName { get; set; }

        [StringLength(20)]
        public string? ProductNumber { get; set; }

        [StringLength(100)]
        public string? ActorFullName { get; set; }

        [StringLength(500)]
        public string? Details { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime? ReadUtc { get; set; }
    }
}
