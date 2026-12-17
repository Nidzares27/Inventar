namespace Inventar.ViewModels.Sales
{
    public sealed class SaleDetailsChangesRequestViewModel
    {
        public string? Customer { get; set; }
        public DateTime? SaleTime { get; set; }
        public DateTime? SaleDate { get; set; }
        public bool GroupByDay { get; set; }
        public bool IsReservation { get; set; }
        public List<SaleDetailsLineChangeViewModel> Lines { get; set; } = [];
    }

    public sealed class SaleDetailsLineChangeViewModel
    {
        public int Id { get; set; }
        public int Quantity { get; set; }
        public decimal Rabat { get; set; }
        public decimal DiscountedPrice { get; set; }
    }
}
