namespace Inventar.ViewModels.Sales
{
    public class PerDayCustomersPurchaseSummary
    {
        public string CustomerName { get; set; }
        public decimal TotalSpent { get; set; }
        public decimal? M2Total { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public bool HasZeroTotalSpent { get; set; }
        public bool HasZeroPriceProduct { get; set; }
        public bool HasTemporaryProduct { get; set; }
        public int? DailySalesCompletionId { get; set; }
        public bool IsCompleted => DailySalesCompletionId.HasValue;
        public bool HasDiaryWarning => HasZeroTotalSpent || HasZeroPriceProduct || HasTemporaryProduct;
    }
}
