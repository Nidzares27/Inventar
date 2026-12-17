using Newtonsoft.Json;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Inventar.Models
{
    public class Prodaja
    {
        public int Id { get; set; }
        [Display(Name = "Product ID")]
        public int TepihId { get; set; }
        [Range(0, int.MaxValue)]
        public int Quantity { get; set; } /*ushort*/
        [Display(Name = "Customer Full Name")]
        [StringLength(50)]
        public string CustomerFullName { get; set; }
        [DisplayFormat(DataFormatString = "{0:dd-MM-yyyy HH:mm:ss}", ApplyFormatInEditMode = true)]
        [Display(Name = "Sale Time")]
        public DateTime VrijemeProdaje { get; set; }
        public decimal Price { get; set; } /*double*/
        public decimal? DirectSaleOriginalTotal { get; set; }
        [Range(0, 100)]
        public decimal? Rabat { get; set; }
        [Range(1, int.MaxValue)]
        public int? CustomWidth { get; set; }
        [Range(1, int.MaxValue)]
        public int? CustomLength { get; set; }
        [Range(0, int.MaxValue)]
        public int? ConsumedLength { get; set; }
        [StringLength(20)]
        public string PlannedPaymentType { get; set; } 
        [StringLength(50)]
        public string Prodavac {  get; set; }
        public bool Disabled { get; set; }
        // Reservations keep the sale-line details but must stay out of normal sales and reports
        // until they are explicitly converted into a completed sale.
        public bool IsReservation { get; set; }
        public int? DailySalesCompletionId { get; set; }
        // Existing sales remain excluded from Diary's forward-only review warnings.
        public bool IsDiaryAlertEligible { get; set; } = true;

        [ForeignKey("TepihId")]
        [InverseProperty("Prodaje")]
        public virtual Tepih Tepih { get; set; } = null!;
        public virtual DailySalesCompletion? DailySalesCompletion { get; set; }

        public virtual ICollection<ProdajaDzakAllocation> DzakAllocations { get; set; } = new List<ProdajaDzakAllocation>();
    }
}
