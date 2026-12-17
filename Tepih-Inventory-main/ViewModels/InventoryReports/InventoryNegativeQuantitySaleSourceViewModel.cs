namespace Inventar.ViewModels.InventoryReports
{
    public class InventoryNegativeQuantitySaleSourceViewModel
    {
        public string CustomerFullName { get; set; } = string.Empty;
        public DateTime SaleTime { get; set; }
        public int QuantitySold { get; set; }
    }
}
