namespace Inventar.ViewModels.Inventory
{
    public class DzakProductListItemViewModel
    {
        public int ProductId { get; set; }
        public string ProductNumber { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string Color { get; set; } = string.Empty;
        public string Size { get; set; } = string.Empty;
        public int BaseQuantity { get; set; }
        public int DzakQuantity { get; set; }
        public int EffectiveQuantity { get; set; }
        public int TotalSacks { get; set; }
    }
}
