using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Inventar.Models
{
    public class ProdajaDzakAllocation
    {
        public int Id { get; set; }

        [Required]
        public int ProdajaId { get; set; }

        // This is audit information only. Dzak rows can be rebuilt after partial depletion.
        public int SourceDzakId { get; set; }

        [Range(1, int.MaxValue)]
        public int Amount { get; set; }

        [Range(1, int.MaxValue)]
        public int SackCapacity { get; set; }

        [StringLength(20)]
        public string? Warehouse { get; set; }

        [ForeignKey(nameof(ProdajaId))]
        public virtual Prodaja Prodaja { get; set; } = null!;
    }
}
