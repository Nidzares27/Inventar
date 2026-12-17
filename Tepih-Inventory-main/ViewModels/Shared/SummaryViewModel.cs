using System.ComponentModel.DataAnnotations;

namespace Inventar.ViewModels.Shared
{
    public class SummaryViewModel
    {
        public string CustomerFullName { get; set; }
        [DisplayFormat(DataFormatString = "{0:dd-MM-yyyy HH:mm:ss}", ApplyFormatInEditMode = true)]
        [Display(Name = "Sale Time")]
        public DateTime VrijemeProdaje { get; set; }
        public DateTime SaleDate { get; set; }
        public string PlannedPaymentType { get; set; }
        public string Prodavac { get; set; }
        public decimal? M2Total { get; set; }
        public decimal TotalPrice { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public int CustomerId { get; set; }
        public bool IsDirectSaleGroup { get; set; }
        public bool IsGroupedByDay { get; set; }
        public bool IsCompleted { get; set; }
        // True when every sale line carrying this completion marker is visible
        // in the currently selected warehouse/type scope.
        public bool CompletionScopeIsolated { get; set; } = true;
        public int? DailySalesCompletionId { get; set; }
        public int? CompletionStartAfterSaleId { get; set; }
        public int? CompletionThroughSaleId { get; set; }
        public List<int> SaleIds { get; set; } = new();
    }
}
