using System.ComponentModel.DataAnnotations;

namespace Inventar.Models
{
    public class CustomerProductRabat
    {
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        public string CustomerFullName { get; set; } = string.Empty;

        [Required]
        [StringLength(20)]
        public string ProductNumber { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string ProductName { get; set; } = string.Empty;

        // Null preserves the original product-wide rabat; per-unit sizes use their canonical WXL key.
        [StringLength(30)]
        public string? ProductSize { get; set; }

        [Range(0, 100)]
        public decimal Rabat { get; set; }
    }
}
