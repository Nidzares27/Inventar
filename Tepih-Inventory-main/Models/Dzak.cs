using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Inventar.Models
{
    public class Dzak
    {
        public int Id { get; set; }

        [Required]
        public int TepihId { get; set; }

        [Range(1, int.MaxValue)]
        public int Sacks { get; set; }

        [Range(1, int.MaxValue)]
        public int Quantity { get; set; }

        // Keeps the original sack capacity when a partial sale creates a remainder row.
        [Range(1, int.MaxValue)]
        public int SackCapacity { get; set; }

        [StringLength(20)]
        public string? Warehouse { get; set; }

        [ForeignKey(nameof(TepihId))]
        public virtual Tepih Tepih { get; set; } = null!;
    }
}
