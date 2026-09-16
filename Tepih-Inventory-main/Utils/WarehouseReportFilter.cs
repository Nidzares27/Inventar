using Inventar.Models;

namespace Inventar.Utils
{
    public readonly record struct WarehouseReportFilter(bool IncludeKasmir, bool IncludeNagrada)
    {
        public static WarehouseReportFilter All => new(true, true);

        public static WarehouseReportFilter FromInputs(bool? includeKasmir, bool? includeNagrada)
        {
            return new WarehouseReportFilter(includeKasmir ?? true, includeNagrada ?? true);
        }

        public IQueryable<Tepih> ApplyToProducts(IQueryable<Tepih> products)
        {
            if (IncludeKasmir && IncludeNagrada)
            {
                return products;
            }

            if (IncludeKasmir)
            {
                return products.Where(product => product.Warehouse == Tepih.KasmirWarehouseValue);
            }

            if (IncludeNagrada)
            {
                return products.Where(product => product.Warehouse == Tepih.NagradaWarehouseValue);
            }

            return products.Where(product => product.Warehouse == null || product.Warehouse == string.Empty);
        }

        public string ToDisplayLabel(string warehouseLabel)
        {
            var selectedWarehouses = new List<string>();

            if (IncludeKasmir)
            {
                selectedWarehouses.Add(Tepih.KasmirWarehouseValue);
            }

            if (IncludeNagrada)
            {
                selectedWarehouses.Add(Tepih.NagradaWarehouseValue);
            }

            return $"{warehouseLabel}: {string.Join(" & ", selectedWarehouses)}";
        }
    }
}
