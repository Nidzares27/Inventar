using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;

namespace Inventar.Models
{
    public class AppUser : IdentityUser
    {
        [StringLength(50)]
        public string FirstName { get; set; }
        [StringLength(50)]
        public string LastName { get; set; }

        // These opt-in permissions intentionally default to false for existing accounts.
        public bool CanViewProductGallery { get; set; }
        public bool CanViewGeneralPrices { get; set; }
        public bool CanViewSales { get; set; }
        public bool CanViewSimilarProductPrice { get; set; }
        public bool CanViewInventoryTotals { get; set; }
        public bool CanViewKasmirWarehouse { get; set; } = true;
        public bool CanViewNagradaWarehouse { get; set; } = true;
        public bool CanViewUnitProducts { get; set; } = true;
        public bool CanViewM2Products { get; set; } = true;
    }
}
