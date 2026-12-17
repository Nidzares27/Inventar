using System.ComponentModel.DataAnnotations;

namespace Inventar.ViewModels.Login_Register
{
    public class RegisterViewModel
    {
        [StringLength(50)]
        [Required]
        public string FirstName { get; set; }
        [StringLength(50)]
        [Required]
        public string LastName { get; set; }
        [Display(Name = "Email Address")]
        [Required(ErrorMessage = "Email address is reqired")]
        public string EmailAddress { get; set; }
        [Required]
        [DataType(DataType.Password)]
        public string Password { get; set; }

        [Display(Name = "Confirm password")]
        [Required(ErrorMessage = "Confirm password is reqired")]
        [DataType(DataType.Password)]
        [Compare("Password", ErrorMessage = "Password do not match")]
        public string ConfirmPassword { get; set; }
        public string UserRole {  get; set; }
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
