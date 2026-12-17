using System.ComponentModel.DataAnnotations;

namespace Inventar.ViewModels.Login_Register
{
    public class UpdateUserPermissionsViewModel
    {
        [Required]
        [EmailAddress]
        public string Email { get; set; } = string.Empty;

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
