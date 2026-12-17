namespace Inventar.ViewModels.Sales
{
    public class MonthlyNoticeViewModel
    {
        public DateOnly CompletedMonth { get; init; }
        public IReadOnlyList<MonthlyNoticeProductViewModel> Products { get; init; } = [];
    }

    public class MonthlyNoticeProductViewModel
    {
        public string ProductNumber { get; init; } = string.Empty;
        public string ProductName { get; init; } = string.Empty;
        public decimal? M2Total { get; init; }
        public int? Quantity { get; init; }
    }
}
