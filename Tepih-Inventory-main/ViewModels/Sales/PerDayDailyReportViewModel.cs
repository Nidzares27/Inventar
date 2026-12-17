namespace Inventar.ViewModels.Sales
{
    public class PerDayDailyReportViewModel
    {
        public DateOnly Date { get; set; }
        public decimal TotalSpentSum { get; set; }
        public decimal TotalM2 { get; set; }
        public int TotalQuantity { get; set; }
        public int TotalQuantityPerM2 { get; set; }
        public int TotalQuantityPerUnit { get; set; }
        public List<PerDayCustomersPurchaseSummary> SalesReport { get; set; } = new();
    }
}
