namespace Inventar.ViewModels.Inventory
{
    public class DzakInstanceListItemViewModel
    {
        public int Id { get; set; }
        public int Sacks { get; set; }
        public int Quantity { get; set; }
        public string? Warehouse { get; set; }
        public int TotalAmount => Sacks * Quantity;
    }
}
