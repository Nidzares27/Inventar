using Microsoft.AspNetCore.Mvc;
using Inventar.Utils;

namespace Inventar.ViewModels.InventoryReports
{
    public sealed class ProductGroupPriceListItemViewModel
    {
        public string ProductNumber { get; init; } = string.Empty;
        public string ProductName { get; init; } = string.Empty;
        public string DisplayProductName { get; init; } = string.Empty;
        public string? ProductSize { get; init; }
        public bool IsUnitPriceGroup { get; init; }
        public long TotalQuantity { get; init; }
        public decimal Price { get; init; }
        public decimal PriceWithRabat { get; init; }
        public decimal GeneralRabat { get; init; }
        public decimal Rabat { get; init; }
    }

    public sealed class ProductGroupPriceUpdateRequestViewModel
    {
        public string? ProductNumber { get; set; }
        public string? ProductName { get; set; }
        public string? ProductSize { get; set; }
        public bool IsUnitPriceGroup { get; set; }
        public decimal? Price { get; set; }
        public List<CustomerProductRabatUpdateViewModel> Rabats { get; set; } = [];
    }

    public sealed class CustomerProductRabatUpdateViewModel
    {
        public string? CustomerFullName { get; set; }
        [ModelBinder(BinderType = typeof(RabatModelBinder))]
        public decimal? Rabat { get; set; }
    }

    public sealed class ProductGroupRabatsUpdateRequestViewModel
    {
        public string? ProductNumber { get; set; }
        public string? ProductName { get; set; }
        public string? ProductSize { get; set; }
        public bool IsUnitPriceGroup { get; set; }
        public List<CustomerProductRabatUpdateViewModel> Rabats { get; set; } = [];
    }

    public sealed class ProductGroupGeneralRabatSaveRequestViewModel
    {
        public string? ProductNumber { get; set; }
        public string? ProductName { get; set; }
        public string? ProductSize { get; set; }
        public bool IsUnitPriceGroup { get; set; }
        [ModelBinder(BinderType = typeof(RabatModelBinder))]
        public decimal? Rabat { get; set; }
    }

    public sealed class ProductGroupPriceWithRabatSaveRequestViewModel
    {
        public string? ProductNumber { get; set; }
        public string? ProductName { get; set; }
        public string? ProductSize { get; set; }
        public bool IsUnitPriceGroup { get; set; }
        public string? CustomerFullName { get; set; }
        public decimal? PriceWithRabat { get; set; }
    }

    public sealed class CustomerProductRabatSaveRequestViewModel
    {
        public string? CustomerFullName { get; set; }
        public string? ProductNumber { get; set; }
        public string? ProductName { get; set; }
        public string? ProductSize { get; set; }
        public bool IsUnitPriceGroup { get; set; }
        [ModelBinder(BinderType = typeof(RabatModelBinder))]
        public decimal? Rabat { get; set; }
    }
}
