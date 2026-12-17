namespace Inventar.ViewModels.Login_Register
{
    public class UserWithRoleViewModel
    {
        public string FirstName { get; set; }
        public string LastName { get; set; }
        public string Email { get; set; }
        public string Role { get; set; }
        public bool CanViewProductGallery { get; set; }
        public bool CanViewGeneralPrices { get; set; }
        public bool CanViewSales { get; set; }
        public bool CanViewSimilarProductPrice { get; set; }
        public bool CanViewInventoryTotals { get; set; }
        public bool CanViewKasmirWarehouse { get; set; }
        public bool CanViewNagradaWarehouse { get; set; }
        public bool CanViewUnitProducts { get; set; }
        public bool CanViewM2Products { get; set; }
    }
}
