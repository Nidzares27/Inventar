using System.ComponentModel.DataAnnotations;

namespace Inventar.Models
{
    public class Tepih
    {
        public const string DefaultShapeValue = "Pravougaoni";
        public const string KasmirWarehouseValue = "Kašmir";
        public const string NagradaWarehouseValue = "Nagrada";

        public int Id { get; set; }
        [StringLength(50)]
        public string Name { get; set; }
        [StringLength(20)]
        public string ProductNumber { get; set; }
        [StringLength(30)]
        public string Model { get; set; }
        [Required]
        [StringLength(100)]
        [Display(Name = "Broader Category")]
        public string BroaderCategory { get; set; } = string.Empty;
        [Required]
        [StringLength(100)]
        [Display(Name = "Narrower Category")]
        public string NarrowerCategory { get; set; } = string.Empty;
        [StringLength(100)]
        public string? Shape { get; set; } = DefaultShapeValue;
        [StringLength(20)]
        public string? Warehouse { get; set; }
        [DisplayFormat(DataFormatString = "{0:dd-MM-yyyy HH:mm:ss}", ApplyFormatInEditMode = true)]
        public string? DateTime { get; set; }
        [Range(0, int.MaxValue)]
        public int Quantity { get; set; } /*short*/
        public string? QRCodeUrl { get; set; }
        [Range(0, int.MaxValue)]
        public int? Length { get; set; } /*ushort*/
        [Range(0, int.MaxValue)]
        public int? Width { get; set; } /*ushort*/
        [StringLength(40)]
        public string Color { get; set; }
        [Range(0, int.MaxValue)]
        public decimal Price { get; set; } /*double*/
        [Range(0, 100)]
        public decimal GeneralRabat { get; set; }
        public bool PerM2 { get; set; }
        public bool PoMjeri { get; set; }
        public bool CreatedForDirectSale { get; set; }
        // Later products are recorded only for sales and are intentionally excluded from inventory.
        public bool IsLaterProduct { get; set; }
        [StringLength(6)]
        public string? UnID { get; set; }
        public string? Description { get; set; }
        public bool Disabled { get; set; }
        // Storefront fields
        public bool IsPublished { get; set; } = true;

        [StringLength(160)]
        public string? Slug { get; set; }

        [Range(0, int.MaxValue)]
        public decimal? OnlinePrice { get; set; }

        [StringLength(240)]
        public string? ShortDescription { get; set; }

        [StringLength(160)]
        public string? SeoTitle { get; set; }

        [StringLength(320)]
        public string? SeoDescription { get; set; }

        [Range(0, int.MaxValue)]
        public int ReservedQuantity { get; set; }

        [Timestamp]
        public byte[]? RowVersion { get; set; }
        public virtual ICollection<Prodaja> Prodaje { get; set; }
        public virtual ICollection<ProductImage> ProductImages { get; set; } = new List<ProductImage>();
        public virtual ICollection<Dzak> Dzaks { get; set; } = new List<Dzak>();
        public virtual ICollection<WebOrderItem> WebOrderItems { get; set; } = new List<WebOrderItem>();
        public virtual ICollection<InventoryReservation> InventoryReservations { get; set; } = new List<InventoryReservation>();
        public virtual ICollection<CustomerProductRefund> CustomerProductRefunds { get; set; } = new List<CustomerProductRefund>();

        public static bool TryNormalizeWarehouse(string? warehouse, out string? normalizedWarehouse)
        {
            normalizedWarehouse = null;
            if (string.IsNullOrWhiteSpace(warehouse))
            {
                return true;
            }

            var normalizedValue = warehouse.Trim();
            if (string.Equals(normalizedValue, KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase))
            {
                normalizedWarehouse = KasmirWarehouseValue;
                return true;
            }

            if (string.Equals(normalizedValue, NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase))
            {
                normalizedWarehouse = NagradaWarehouseValue;
                return true;
            }

            return false;
        }
    }
}
