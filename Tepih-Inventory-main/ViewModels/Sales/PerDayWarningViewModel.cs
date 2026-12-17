namespace Inventar.ViewModels.Sales
{
    public class PerDayWarningViewModel
    {
        public DateOnly Date { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public bool HasZeroTotalSpent { get; set; }
        public bool HasZeroPriceProduct { get; set; }
        public bool HasTemporaryProduct { get; set; }
    }
}
