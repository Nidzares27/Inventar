namespace Inventar.ViewModels.Inventory
{
    public class DzakAllocationItemViewModel
    {
        public int DzakId { get; set; }
        public int Sacks { get; set; }
        public int Quantity { get; set; }
        public int SackCapacity { get; set; }
        public string? Warehouse { get; set; }
        public int SelectedAmount { get; set; }
        public int TotalAmount => Sacks * Quantity;
    }
}
