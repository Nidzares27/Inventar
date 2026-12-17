using ClosedXML.Excel;
using Inventar.Data;
using Inventar.Helpers;
using Inventar.Interfaces;
using Inventar.Middleware;
using Inventar.Models;
using Inventar.Services;
using Inventar.Utils;
using Inventar.ViewModels.Inventory;
using Inventar.ViewModels.Pdf;
using iText.IO.Font;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Borders;
using iText.Layout.Element;
using iText.Layout.Properties;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using SendGrid;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ZXing;
using ZXing.QrCode;
using static iText.Kernel.Font.PdfFontFactory;
using static iText.StyledXmlParser.Jsoup.Select.Evaluator;
using static System.Formats.Asn1.AsnWriter;
using static System.Net.Mime.MediaTypeNames;
using static System.Runtime.InteropServices.JavaScript.JSType;
using AppResource = Inventar.Resources.Resource;

namespace Inventar.Controllers
{
    [Authorize]
    public class InventoryItemController : Controller
    {
        private const string DirectSaleTypePerUnit = "perunit";
        private const string DirectSaleTypePerM2 = "perm2";
        private const string DirectSaleTypePerMeasure = "permeasure";
        private const string LastScanValueSessionKey = "lastScanValue";
        private const string LastScanTimeSessionKey = "lastScanTime";
        private const string CreateFormStateTempDataKey = "CreateFormState";
        private const string BulkProductImportArchiveSessionKey = "BulkProductImportArchive";
        private const string BulkProductImportArchiveFileNameSessionKey = "BulkProductImportArchiveFileName";
        private const string PendingBulkProductImportFileSessionKey = "PendingBulkProductImportFile";
        private const string PendingBulkProductImportTokenSessionKey = "PendingBulkProductImportToken";
        private const string PendingBulkProductImportConflictsSessionKey = "PendingBulkProductImportConflicts";
        private const string LiveCartDisplayCodeSessionKey = LiveCartDisplaySessionKeys.Code;
        private const string LiveCartDisplayDeviceSessionKey = LiveCartDisplaySessionKeys.DeviceId;
        private const string PurchaseSubmissionTokenSessionKey = "PurchaseSubmissionToken";
        private const int DuplicateFastScanWindowMs = 800;
        private const string DzakRowHighlightHex = "#ecd7b3";

        private readonly record struct UserInventoryVisibility(
            bool IncludeKasmir,
            bool IncludeNagrada,
            bool IncludeUnit,
            bool IncludeM2)
        {
            public static UserInventoryVisibility All => new(true, true, true, true);

            public bool Includes(Tepih product)
            {
                var isM2Like = QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri);
                if (isM2Like ? !IncludeM2 : !IncludeUnit)
                {
                    return false;
                }

                if (IncludeKasmir && IncludeNagrada)
                {
                    return true;
                }

                return (IncludeKasmir && string.Equals(product.Warehouse, Tepih.KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase)) ||
                       (IncludeNagrada && string.Equals(product.Warehouse, Tepih.NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase));
            }

            public IQueryable<Tepih> ApplyToProducts(IQueryable<Tepih> products)
            {
                if (!IncludeUnit && !IncludeM2)
                {
                    return products.Where(_ => false);
                }

                if (!IncludeUnit)
                {
                    products = products.Where(product => product.PerM2 || product.PoMjeri);
                }
                else if (!IncludeM2)
                {
                    products = products.Where(product => !product.PerM2 && !product.PoMjeri);
                }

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

                return products.Where(_ => false);
            }
        }

        private readonly record struct WarehouseProductGroupKey(string ProductNumber, string ProductName);

        private sealed class ReturnSaleSnapshot
        {
            public int TepihId { get; set; }
            public int Quantity { get; set; }
            public string CustomerFullName { get; set; } = string.Empty;
            public DateTime SaleTime { get; set; }
            public decimal Price { get; set; }
            public decimal? DirectSaleOriginalTotal { get; set; }
            public decimal? Rabat { get; set; }
            public int? CustomWidth { get; set; }
            public int? CustomLength { get; set; }
            public int? ConsumedLength { get; set; }
            public string? PlannedPaymentType { get; set; }
            public string? Seller { get; set; }
            public int? DailySalesCompletionId { get; set; }
            public bool IsDiaryAlertEligible { get; set; }
            public ReturnProductSnapshot? Product { get; set; }
        }

        private sealed class ReturnProductSnapshot
        {
            public string Name { get; set; } = string.Empty;
            public string ProductNumber { get; set; } = string.Empty;
            public string Model { get; set; } = string.Empty;
            public string BroaderCategory { get; set; } = string.Empty;
            public string NarrowerCategory { get; set; } = string.Empty;
            public string? Shape { get; set; }
            public string? Warehouse { get; set; }
            public string? DateTime { get; set; }
            public string Color { get; set; } = string.Empty;
            public decimal Price { get; set; }
            public decimal GeneralRabat { get; set; }
            public bool PerM2 { get; set; }
            public bool PoMjeri { get; set; }
            public bool CreatedForDirectSale { get; set; }
            public bool IsLaterProduct { get; set; }
            public string? Description { get; set; }
            public int? Width { get; set; }
            public int? Length { get; set; }
        }

        private sealed class ReturnDzakAllocationSnapshot
        {
            public int SourceDzakId { get; set; }
            public int Amount { get; set; }
            public int SackCapacity { get; set; }
            public string? Warehouse { get; set; }
        }

        private sealed record InventoryComputedRow(
            Tepih Product,
            int EffectiveQuantity,
            int DisplayQuantity,
            decimal? M2,
            decimal? M2Total);

        private readonly ITepihRepository _tepihRepository;
        private readonly ApplicationDbContext _context;
        private readonly IPhotoService _photoService;
        private readonly IPlacanjeRepository _placanjeRepository;
        private readonly ILogger<InventoryItemController> _logger;
        private readonly ISessionService _sessionService;
        private readonly IWebHostEnvironment _env;
        private readonly UserManager<AppUser> _userManager;
        private readonly BulkProductExcelService _bulkProductExcelService;
        private readonly IBusinessAuditLogger _businessAuditLogger;
        private readonly IRazorPartialRenderer _razorPartialRenderer;
        private readonly ILiveCartDisplayService _liveCartDisplayService;
        private readonly IProductCatalogPdfService _productCatalogPdfService;

        public InventoryItemController(
            ITepihRepository tepihRepository,
            ApplicationDbContext context,
            IPhotoService photoService,
            IPlacanjeRepository placanjeRepository,
            ILogger<InventoryItemController> logger,
            ISessionService sessionService,
            IWebHostEnvironment env,
            UserManager<AppUser> userManager,
            BulkProductExcelService bulkProductExcelService,
            IBusinessAuditLogger businessAuditLogger,
            IRazorPartialRenderer razorPartialRenderer,
            ILiveCartDisplayService liveCartDisplayService,
            IProductCatalogPdfService productCatalogPdfService)
        {
            this._tepihRepository = tepihRepository;
            this._context = context;
            this._photoService = photoService;
            this._placanjeRepository = placanjeRepository;
            this._logger = logger;
            this._sessionService = sessionService;
            this._env = env;
            this._userManager = userManager;
            _bulkProductExcelService = bulkProductExcelService;
            _businessAuditLogger = businessAuditLogger;
            _razorPartialRenderer = razorPartialRenderer;
            _liveCartDisplayService = liveCartDisplayService;
            _productCatalogPdfService = productCatalogPdfService;
        }

        private async Task<bool> CanViewProductGalleryAsync()
        {
            if (User.IsInRole("admin") || User.IsInRole("superadmin"))
            {
                return true;
            }

            if (!User.IsInRole("employee") && !User.IsInRole("user"))
            {
                return false;
            }

            var currentUser = await _userManager.GetUserAsync(User);
            return currentUser?.CanViewProductGallery == true;
        }

        private async Task<bool> CanViewSimilarProductPriceAsync()
        {
            if (User.IsInRole("admin") || User.IsInRole("superadmin"))
            {
                return true;
            }

            if (!User.IsInRole("employee"))
            {
                return false;
            }

            var currentUser = await _userManager.GetUserAsync(User);
            return currentUser?.CanViewSimilarProductPrice == true;
        }

        private async Task<UserInventoryVisibility> GetUserInventoryVisibilityAsync()
        {
            if (!User.IsInRole("user"))
            {
                return UserInventoryVisibility.All;
            }

            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser == null)
            {
                return new UserInventoryVisibility(false, false, false, false);
            }

            return new UserInventoryVisibility(
                currentUser.CanViewKasmirWarehouse,
                currentUser.CanViewNagradaWarehouse,
                currentUser.CanViewUnitProducts,
                currentUser.CanViewM2Products);
        }

        private static List<DzakFormRowViewModel> NormalizeDzakRows(IEnumerable<DzakFormRowViewModel>? dzakRows)
        {
            return dzakRows?
                .Where(row => row != null && (row.Sacks.HasValue || row.Quantity.HasValue))
                .Select(row => new DzakFormRowViewModel
                {
                    Sacks = row.Sacks,
                    Quantity = row.Quantity,
                    Warehouse = NormalizeDzakWarehouse(row.Warehouse)
                })
                .ToList() ?? new List<DzakFormRowViewModel>();
        }

        private static string? NormalizeDzakWarehouse(string? warehouse)
        {
            return Tepih.TryNormalizeWarehouse(warehouse, out var normalizedWarehouse)
                ? normalizedWarehouse
                : warehouse?.Trim();
        }

        private static bool TryNormalizeDzakWarehouse(string? warehouse, out string? normalizedWarehouse)
        {
            return Tepih.TryNormalizeWarehouse(warehouse, out normalizedWarehouse);
        }

        private bool TryValidateDzakRows(
            IEnumerable<DzakFormRowViewModel>? dzakRows,
            out List<DzakFormRowViewModel> normalizedRows,
            out string? errorMessage)
        {
            normalizedRows = NormalizeDzakRows(dzakRows);
            errorMessage = null;

            foreach (var row in normalizedRows)
            {
                if (!row.Sacks.HasValue || !row.Quantity.HasValue)
                {
                    errorMessage = GetLocalizedText("SackRowRequiresValues", "Each sack row must include both sacks and quantity.");
                    return false;
                }

                if (row.Sacks.Value <= 0 || row.Quantity.Value <= 0)
                {
                    errorMessage = GetLocalizedText("SackRowPositiveValues", "Sack values must be greater than zero.");
                    return false;
                }

                if (!TryNormalizeDzakWarehouse(row.Warehouse, out var normalizedWarehouse))
                {
                    errorMessage = GetLocalizedText("InvalidWarehouse", "Warehouse must be Kašmir or Nagrada.");
                    return false;
                }

                row.Warehouse = normalizedWarehouse;
            }

            return true;
        }

        private static void SetCreateDzakRowsViewData(Controller controller, IEnumerable<DzakFormRowViewModel>? dzakRows)
        {
            controller.ViewBag.DzakRows = NormalizeDzakRows(dzakRows);
        }

        private static List<DzakFormRowViewModel> AggregateDzakRowsByQuantityAndWarehouse(IEnumerable<DzakFormRowViewModel> dzakRows)
        {
            return NormalizeDzakRows(dzakRows)
                .Where(row => row.Sacks.HasValue && row.Quantity.HasValue)
                .GroupBy(row => new { Quantity = row.Quantity!.Value, row.Warehouse })
                .Select(group => new DzakFormRowViewModel
                {
                    Quantity = group.Key.Quantity,
                    Sacks = group.Sum(row => row.Sacks!.Value),
                    Warehouse = group.Key.Warehouse
                })
                .OrderByDescending(row => row.Quantity)
                .ToList();
        }

        private void NormalizeTrackedDzaksForProduct(Tepih product)
        {
            var existingDzaks = product.Dzaks.ToList();

            foreach (var invalidDzak in existingDzaks.Where(dzak => dzak.Sacks <= 0 || dzak.Quantity <= 0).ToList())
            {
                product.Dzaks.Remove(invalidDzak);
                _context.Dzaks.Remove(invalidDzak);
            }

            var validDzaks = product.Dzaks
                .Where(dzak => dzak.Sacks > 0 && dzak.Quantity > 0)
                .ToList();

            foreach (var dzak in validDzaks)
            {
                dzak.Warehouse = NormalizeDzakWarehouse(dzak.Warehouse);
                dzak.SackCapacity = dzak.SackCapacity > 0
                    ? dzak.SackCapacity
                    : dzak.Quantity;
            }

            foreach (var quantityGroup in validDzaks.GroupBy(dzak => new { dzak.Quantity, dzak.SackCapacity, dzak.Warehouse }))
            {
                var primaryDzak = quantityGroup
                    .OrderBy(dzak => dzak.Id)
                    .First();

                primaryDzak.Sacks = quantityGroup.Sum(dzak => dzak.Sacks);

                foreach (var duplicateDzak in quantityGroup.Skip(1).ToList())
                {
                    product.Dzaks.Remove(duplicateDzak);
                    _context.Dzaks.Remove(duplicateDzak);
                }
            }
        }

        private async Task AddDzaksAsync(int productId, IEnumerable<DzakFormRowViewModel> dzakRows)
        {
            var rows = AggregateDzakRowsByQuantityAndWarehouse(dzakRows);
            if (rows.Count == 0)
            {
                return;
            }

            var product = await _context.Tepisi
                .Include(item => item.Dzaks)
                .FirstOrDefaultAsync(item => item.Id == productId && !item.Disabled);

            if (product == null)
            {
                throw new InvalidOperationException($"Product {productId} was not found while adding sacks.");
            }

            foreach (var row in rows)
            {
                var existingDzak = product.Dzaks.FirstOrDefault(item =>
                    item.Quantity == row.Quantity &&
                    item.SackCapacity == row.Quantity &&
                    item.Sacks > 0 &&
                    item.Quantity > 0 &&
                    string.Equals(item.Warehouse, row.Warehouse, StringComparison.Ordinal));

                if (existingDzak != null)
                {
                    existingDzak.Sacks += row.Sacks!.Value;
                    continue;
                }

                product.Dzaks.Add(new Dzak
                {
                    TepihId = productId,
                    Sacks = row.Sacks!.Value,
                    Quantity = row.Quantity!.Value,
                    SackCapacity = row.Quantity.Value,
                    Warehouse = row.Warehouse
                });
            }

            NormalizeTrackedDzaksForProduct(product);
            await _context.SaveChangesAsync();
        }

        private async Task<Dictionary<int, List<Dzak>>> LoadDzaksByProductIdAsync(IEnumerable<int> productIds)
        {
            var ids = productIds.Distinct().ToList();
            if (ids.Count == 0)
            {
                return new Dictionary<int, List<Dzak>>();
            }

            return await _context.Dzaks
                .AsNoTracking()
                .Where(dzak => ids.Contains(dzak.TepihId))
                .GroupBy(dzak => dzak.TepihId)
                .ToDictionaryAsync(group => group.Key, group => group.OrderByDescending(item => item.Quantity).ThenByDescending(item => item.Sacks).ToList());
        }

        private async Task<List<Dzak>> LoadProductDzaksAsync(int productId)
        {
            return await _context.Dzaks
                .AsNoTracking()
                .Where(dzak => dzak.TepihId == productId)
                .OrderByDescending(dzak => dzak.Quantity)
                .ThenByDescending(dzak => dzak.Sacks)
                .ToListAsync();
        }

        private static List<DzakAllocationItemViewModel> NormalizeDzakAllocationSelections(IEnumerable<DzakAllocationItemViewModel>? items)
        {
            return items?
                .Where(item => item != null && item.SelectedAmount > 0)
                .GroupBy(item => item.DzakId)
                .Select(group =>
                {
                    var firstItem = group.First();
                    return new DzakAllocationItemViewModel
                    {
                        DzakId = group.Key,
                        Sacks = firstItem.Sacks,
                        Quantity = firstItem.Quantity,
                        SackCapacity = firstItem.SackCapacity,
                        Warehouse = firstItem.Warehouse,
                        SelectedAmount = group.Sum(item => item.SelectedAmount)
                    };
                })
                .ToList() ?? new List<DzakAllocationItemViewModel>();
        }

        private static int CalculateTotalSelectedDzakAmount(IEnumerable<DzakAllocationItemViewModel>? items)
        {
            return items?.Sum(item => Math.Max(item.SelectedAmount, 0)) ?? 0;
        }

        private static ScannedProductViewModel? FindDzakSaleLine(IEnumerable<ScannedProductViewModel> scannedProducts, int productId, string? preferredLineId = null)
        {
            if (!string.IsNullOrWhiteSpace(preferredLineId))
            {
                var preferredLine = scannedProducts.FirstOrDefault(product =>
                    product.Id == productId &&
                    product.IsDzakSale &&
                    string.Equals(product.LineId, preferredLineId, StringComparison.OrdinalIgnoreCase));

                if (preferredLine != null)
                {
                    return preferredLine;
                }
            }

            return scannedProducts.FirstOrDefault(product => product.Id == productId && product.IsDzakSale);
        }

        private static ScannedProductViewModel? FindRegularScannedProductLine(IEnumerable<ScannedProductViewModel> scannedProducts, int productId, string? preferredLineId = null)
        {
            if (!string.IsNullOrWhiteSpace(preferredLineId))
            {
                var preferredLine = scannedProducts.FirstOrDefault(product =>
                    product.Id == productId &&
                    !product.ExistingSaleId.HasValue &&
                    !product.IsDzakSale &&
                    !product.PoMjeri &&
                    string.Equals(product.LineId, preferredLineId, StringComparison.OrdinalIgnoreCase));

                if (preferredLine != null)
                {
                    return preferredLine;
                }
            }

            return scannedProducts.FirstOrDefault(product =>
                product.Id == productId &&
                !product.ExistingSaleId.HasValue &&
                !product.IsDzakSale &&
                !product.PoMjeri);
        }

        private async Task<ScannedProductViewModel> BuildDzakSaleScannedProductAsync(
            Tepih product,
            IEnumerable<DzakAllocationItemViewModel> allocations,
            string? existingLineId = null)
        {
            var normalizedAllocations = NormalizeDzakAllocationSelections(allocations);
            var scannedProduct = await BuildRegularScannedProductAsync(product);
            scannedProduct.LineId = existingLineId ?? scannedProduct.LineId;
            scannedProduct.IsDzakSale = true;
            scannedProduct.HasDzakInventory = true;
            scannedProduct.DzakAllocations = normalizedAllocations;
            scannedProduct.Quantity = CalculateTotalSelectedDzakAmount(normalizedAllocations);
            RecalculateScannedProductTotals(scannedProduct);
            return scannedProduct;
        }

        private void ApplyDzakDepletion(Tepih product, IReadOnlyDictionary<int, int> selectedAmountsByDzakId)
        {
            foreach (var selectedAmountEntry in selectedAmountsByDzakId)
            {
                var dzak = product.Dzaks.First(item => item.Id == selectedAmountEntry.Key);
                var sackCapacity = dzak.SackCapacity > 0
                    ? dzak.SackCapacity
                    : dzak.Quantity;
                var remainingUnits = DzakHelper.CalculateUnits(dzak) - selectedAmountEntry.Value;

                product.Dzaks.Remove(dzak);
                _context.Dzaks.Remove(dzak);

                foreach (var remainingPart in DzakHelper.BuildRemainingParts(sackCapacity, remainingUnits))
                {
                    product.Dzaks.Add(new Dzak
                    {
                        TepihId = product.Id,
                        Sacks = remainingPart.Sacks,
                        Quantity = remainingPart.Quantity,
                        SackCapacity = sackCapacity,
                        Warehouse = dzak.Warehouse
                    });
                }
            }

            NormalizeTrackedDzaksForProduct(product);
        }

        private static int CalculateAvailableQuantity(Tepih tepih, IEnumerable<Dzak>? dzaks)
        {
            return Math.Max(DzakHelper.CalculateEffectiveQuantity(tepih.Quantity, dzaks) - tepih.ReservedQuantity, 0);
        }

        private static string FormatInventorySize(Tepih product)
        {
            return product.Width.HasValue && product.Length.HasValue
                ? $"{product.Width}X{product.Length}"
                : string.Empty;
        }

        private static bool MatchesInventoryFilter(string? value, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(value) &&
                   string.Equals(value.Trim(), filter.Trim(), StringComparison.CurrentCultureIgnoreCase);
        }

        private static string NormalizeFilterOptionKey(string? value)
        {
            return string.IsNullOrWhiteSpace(value)
                ? string.Empty
                : value.Trim().ToUpperInvariant();
        }

        private static List<InventoryFilterOptionRowViewModel> BuildInventoryFilterOptionRows(IEnumerable<Tepih> products)
        {
            return products
                .Select(product => new InventoryFilterOptionRowViewModel
                {
                    Name = TextEncodingHelper.Decode(product.Name)?.Trim() ?? string.Empty,
                    Model = TextEncodingHelper.Decode(product.Model)?.Trim() ?? string.Empty,
                    Color = TextEncodingHelper.Decode(product.Color)?.Trim() ?? string.Empty,
                    Size = FormatInventorySize(product).Trim()
                })
                .Where(row =>
                    !string.IsNullOrWhiteSpace(row.Name) ||
                    !string.IsNullOrWhiteSpace(row.Model) ||
                    !string.IsNullOrWhiteSpace(row.Color) ||
                    !string.IsNullOrWhiteSpace(row.Size))
                .GroupBy(row => new
                {
                    Name = NormalizeFilterOptionKey(row.Name),
                    Model = NormalizeFilterOptionKey(row.Model),
                    Color = NormalizeFilterOptionKey(row.Color),
                    Size = NormalizeFilterOptionKey(row.Size)
                })
                .Select(group => group.First())
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Model, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Color, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Size, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private void SetUserInventoryOptionsViewData(IEnumerable<Tepih> products)
        {
            var optionRows = BuildInventoryFilterOptionRows(products);
            ViewBag.UserInventoryOptionRows = optionRows;

            ViewBag.UserInventoryNameOptions = optionRows
                .Select(row => row.Name)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .Cast<string>()
                .ToList();

            ViewBag.UserInventoryModelOptions = optionRows
                .Select(row => row.Model)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .Cast<string>()
                .ToList();

            ViewBag.UserInventoryColorOptions = optionRows
                .Select(row => row.Color)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .Cast<string>()
                .ToList();

            ViewBag.UserInventorySizeOptions = optionRows
                .Select(row => row.Size)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .Cast<string>()
                .ToList();
        }

        private static void MoveScannedProductToFront(List<ScannedProductViewModel> scannedProducts, ScannedProductViewModel line)
        {
            line.ActivityOrder = NextScannedProductActivityOrder();
            if (scannedProducts.Remove(line))
            {
                scannedProducts.Insert(0, line);
            }
        }

        private static void InsertScannedProductAtFront(List<ScannedProductViewModel> scannedProducts, ScannedProductViewModel line)
        {
            line.ActivityOrder = NextScannedProductActivityOrder();
            scannedProducts.Insert(0, line);
        }

        public async Task<IActionResult> Index(string? name, string? model, string? color, string? size, bool submitted = false)
        {
            try
            {
                var isUser = User.IsInRole("user");
                var isEmployee = User.IsInRole("employee");
                var isAdminLike = User.IsInRole("admin") || User.IsInRole("superadmin");

                var currentUser = isUser || isEmployee
                    ? await _userManager.GetUserAsync(User)
                    : null;

                ViewBag.CanViewProductGallery = isAdminLike || currentUser?.CanViewProductGallery == true;
                var userInventoryVisibility = isUser
                    ? currentUser == null
                        ? new UserInventoryVisibility(false, false, false, false)
                        : new UserInventoryVisibility(
                            currentUser.CanViewKasmirWarehouse,
                            currentUser.CanViewNagradaWarehouse,
                            currentUser.CanViewUnitProducts,
                            currentUser.CanViewM2Products)
                    : UserInventoryVisibility.All;
                ViewBag.ShowInventoryWarehouseFilters = !isUser ||
                    (userInventoryVisibility.IncludeKasmir && userInventoryVisibility.IncludeNagrada);
                var trimmedName = name?.Trim() ?? string.Empty;
                var trimmedModel = model?.Trim() ?? string.Empty;
                var trimmedColor = color?.Trim() ?? string.Empty;
                var trimmedSize = size?.Trim() ?? string.Empty;
                var hasUserFilter = !string.IsNullOrWhiteSpace(trimmedName) ||
                                    !string.IsNullOrWhiteSpace(trimmedModel) ||
                                    !string.IsNullOrWhiteSpace(trimmedColor) ||
                                    !string.IsNullOrWhiteSpace(trimmedSize);

                ViewBag.UserInventoryName = trimmedName;
                ViewBag.UserInventoryModel = trimmedModel;
                ViewBag.UserInventoryColor = trimmedColor;
                ViewBag.UserInventorySize = trimmedSize;
                ViewBag.UserInventoryFilterSubmitted = submitted;
                ViewBag.ShowUserInventoryTable = !isUser || (submitted && hasUserFilter);

                var tepisi = new List<Tepih>();
                if (isUser)
                {
                    tepisi = await _context.Tepisi
                        .AsNoTracking()
                        .Where(product => !product.Disabled && !product.CreatedForDirectSale)
                        .ToListAsync();

                    tepisi = tepisi.Where(userInventoryVisibility.Includes).ToList();
                    TextEncodingHelper.DecodeProductsForDisplay(tepisi);
                    SetUserInventoryOptionsViewData(tepisi);
                }

                if (isUser && submitted && !hasUserFilter)
                {
                    ViewBag.UserInventoryValidationMessage = Inventar.Resources.Resource.AtLeastOneParam;
                    return View(Enumerable.Empty<Tepih>());
                }

                if (isUser && !submitted)
                {
                    return View(Enumerable.Empty<Tepih>());
                }

                return View(Enumerable.Empty<Tepih>());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading inventory!");
                // Redirecting to Home would loop because an authenticated user is sent back to inventory.
                return View("~/Views/Home/Error.cshtml");
            }
        }

        [HttpGet]
        public async Task<IActionResult> IndexTableData([FromQuery] InventoryTableRequestViewModel request)
        {
            try
            {
                var isUser = User.IsInRole("user");
                var isEmployee = User.IsInRole("employee");
                var isAdminLike = User.IsInRole("admin") || User.IsInRole("superadmin");
                var currentUser = isUser || isEmployee
                    ? await _userManager.GetUserAsync(User)
                    : null;
                var visibility = isUser
                    ? currentUser == null
                        ? new UserInventoryVisibility(false, false, false, false)
                        : new UserInventoryVisibility(
                            currentUser.CanViewKasmirWarehouse,
                            currentUser.CanViewNagradaWarehouse,
                            currentUser.CanViewUnitProducts,
                            currentUser.CanViewM2Products)
                    : UserInventoryVisibility.All;

                var hasUserFilter = !string.IsNullOrWhiteSpace(request.UserName) ||
                                    !string.IsNullOrWhiteSpace(request.UserModel) ||
                                    !string.IsNullOrWhiteSpace(request.UserColor) ||
                                    !string.IsNullOrWhiteSpace(request.UserSize);
                if (isUser && !hasUserFilter)
                {
                    return Json(new { draw = request.Draw, recordsTotal = 0, recordsFiltered = 0, data = Array.Empty<object>(), rowsHtml = string.Empty, productIds = Array.Empty<int>(), totals = new { quantityPerM2 = 0, quantityPerUnit = 0, m2 = 0m } });
                }

                var products = ((await _tepihRepository.GetAllUndisabledAsync())?.ToList() ?? new List<Tepih>())
                    .Where(visibility.Includes)
                    .ToList();
                TextEncodingHelper.DecodeProductsForDisplay(products);

                if (isUser)
                {
                    products = products.Where(product =>
                        MatchesInventoryFilter(product.Name, request.UserName) &&
                        MatchesInventoryFilter(product.Model, request.UserModel) &&
                        MatchesInventoryFilter(product.Color, request.UserColor) &&
                        MatchesInventoryFilter(FormatInventorySize(product), request.UserSize)).ToList();
                }

                var recordsTotal = products.Count;
                products = products.Where(product =>
                    MatchesWarehouseFilter(product, request.IncludeKasmir, request.IncludeNagrada) &&
                    MatchesTypeFilter(product, request.IncludeUnit, request.IncludeM2) &&
                    MatchesDataTableFilter(product.Id.ToString(CultureInfo.InvariantCulture), request.FilterId) &&
                    MatchesDataTableFilter(product.ProductNumber, request.FilterProductNumber) &&
                    MatchesDataTableFilter(product.Name, request.FilterName) &&
                    MatchesDataTableFilter($"{product.Price:0.00} €", request.FilterPrice) &&
                    MatchesDataTableFilter(product.Model, request.FilterModel) &&
                    MatchesDataTableFilter(product.Color, request.FilterColor) &&
                    MatchesDataTableFilter(FormatInventorySize(product), request.FilterSize) &&
                    MatchesDataTableFilter(DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks).ToString(CultureInfo.InvariantCulture), request.FilterQuantity) &&
                    MatchesExactDataTableFilter(product.ProductNumber, request.ExactProductNumber) &&
                    MatchesExactDataTableFilter(product.Name, request.ExactName) &&
                    MatchesExactDataTableFilter(product.Model, request.ExactModel) &&
                    MatchesExactDataTableFilter(product.Color, request.ExactColor) &&
                    MatchesInventoryFilter(product.ProductNumber, request.NotificationProductNumber) &&
                    MatchesInventoryFilter(product.Name, request.NotificationProductName)).ToList();

                var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                    products.Where(product => product.PoMjeri).Select(product => product.Id));
                var rows = products
                    .Select(product =>
                    {
                        var effectiveQuantity = DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks);
                        var displayQuantity = isUser
                            ? Math.Max(effectiveQuantity - Math.Max(product.ReservedQuantity, 0), 0)
                            : effectiveQuantity;
                        var m2 = PoMjeriHelper.CalculateInventoryDisplayM2PerUnit(product, remainingLengths);
                        var m2Total = PoMjeriHelper.CalculateInventoryDisplayM2Total(product, remainingLengths, displayQuantity);
                        return new InventoryComputedRow(product, effectiveQuantity, displayQuantity, m2, m2Total);
                    })
                    .Where(row =>
                        MatchesDataTableFilter(row.M2?.ToString("0.00", CultureInfo.InvariantCulture), request.FilterM2) &&
                        MatchesDataTableFilter(row.M2Total?.ToString("0.00", CultureInfo.InvariantCulture), request.FilterM2Total))
                    .ToList();

                var totals = new
                {
                    quantityPerM2 = rows.Where(row => QuantitySplitHelper.IsM2Like(row.Product.PerM2, row.Product.PoMjeri)).Sum(row => row.DisplayQuantity),
                    quantityPerUnit = rows.Where(row => !QuantitySplitHelper.IsM2Like(row.Product.PerM2, row.Product.PoMjeri)).Sum(row => row.DisplayQuantity),
                    m2 = rows.Sum(row => row.M2Total ?? 0m)
                };
                var recordsFiltered = rows.Count;
                var filterOptions = rows.Select(row => new Dictionary<int, string?>
                {
                    [2] = row.Product.ProductNumber,
                    [3] = row.Product.Name,
                    [5] = row.Product.Model,
                    [6] = row.Product.Color
                }).ToList();

                if (request.IdsOnly)
                {
                    return Json(new { productIds = rows.Select(row => row.Product.Id).ToArray() });
                }

                var orderedRows = OrderInventoryRows(rows, request.OrderColumn, request.OrderDirection);
                var pageRows = request.ExportAll
                    ? orderedRows.ToList()
                    : orderedRows.Skip(Math.Max(request.Start, 0)).Take(Math.Clamp(request.Length, 10, 100)).ToList();
                var rowsHtml = await _razorPartialRenderer.RenderAsync(
                    ControllerContext,
                    "~/Views/InventoryItem/_InventoryTableRows.cshtml",
                    new InventoryTableRowsViewModel
                    {
                        Products = pageRows.Select(row => row.Product).ToList(),
                        RemainingLengths = remainingLengths,
                        IsAdminLike = isAdminLike,
                        IsEmployee = isEmployee,
                        IsUser = isUser,
                        CanViewProductGallery = isAdminLike || currentUser?.CanViewProductGallery == true
                    });

                return Json(new
                {
                    draw = request.Draw,
                    recordsTotal,
                    recordsFiltered,
                    data = Array.Empty<object>(),
                    rowsHtml,
                    totals,
                    filterOptions
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading a paged inventory table request.");
                return StatusCode(500, new { message = "Unable to load inventory data." });
            }
        }

        private static bool MatchesWarehouseFilter(Tepih product, bool includeKasmir, bool includeNagrada)
        {
            if (includeKasmir && includeNagrada)
            {
                return true;
            }

            if (includeKasmir)
            {
                return string.Equals(product.Warehouse, Tepih.KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase);
            }

            if (includeNagrada)
            {
                return string.Equals(product.Warehouse, Tepih.NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase);
            }

            return string.IsNullOrWhiteSpace(product.Warehouse);
        }

        private static bool MatchesTypeFilter(Tepih product, bool includeUnit, bool includeM2)
        {
            if (!includeUnit && !includeM2)
            {
                return true;
            }

            return QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri)
                ? includeM2
                : includeUnit;
        }

        private static bool MatchesDataTableFilter(string? value, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(value) && filter
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .All(term => value.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        }

        private static bool MatchesExactDataTableFilter(string? value, string? exactFilter)
        {
            return string.IsNullOrWhiteSpace(exactFilter) ||
                   string.Equals(value?.Trim(), exactFilter.Trim(), StringComparison.CurrentCultureIgnoreCase);
        }

        private static IOrderedEnumerable<InventoryComputedRow> OrderInventoryRows(
            IEnumerable<InventoryComputedRow> rows,
            int column,
            string? direction)
        {
            var descending = !string.Equals(direction, "asc", StringComparison.OrdinalIgnoreCase);
            return column switch
            {
                0 or 1 => descending ? rows.OrderByDescending(row => row.Product.Id) : rows.OrderBy(row => row.Product.Id),
                2 => descending ? rows.OrderByDescending(row => row.Product.ProductNumber, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.ProductNumber, StringComparer.CurrentCultureIgnoreCase),
                3 => descending ? rows.OrderByDescending(row => row.Product.Name, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.Name, StringComparer.CurrentCultureIgnoreCase),
                4 => descending ? rows.OrderByDescending(row => row.Product.Price) : rows.OrderBy(row => row.Product.Price),
                5 => descending ? rows.OrderByDescending(row => row.Product.Model, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.Model, StringComparer.CurrentCultureIgnoreCase),
                6 => descending ? rows.OrderByDescending(row => row.Product.Color, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Product.Color, StringComparer.CurrentCultureIgnoreCase),
                7 => descending ? rows.OrderByDescending(row => FormatInventorySize(row.Product), StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => FormatInventorySize(row.Product), StringComparer.CurrentCultureIgnoreCase),
                8 => descending ? rows.OrderByDescending(row => row.M2) : rows.OrderBy(row => row.M2),
                10 => descending ? rows.OrderByDescending(row => row.M2Total) : rows.OrderBy(row => row.M2Total),
                _ => descending ? rows.OrderByDescending(row => row.DisplayQuantity) : rows.OrderBy(row => row.DisplayQuantity)
            };
        }

        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> QRCodesGrouped(
            bool? includeKasmir,
            bool? includeNagrada,
            bool? includeUnit,
            bool? includeM2)
        {
            try
            {
                var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
                var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
                SetGroupedInventoryFilterViewData(warehouseFilter, typeFilter.IncludeUnit, typeFilter.IncludeM2);

                var productsQuery = _context.Tepisi
                    .Include(product => product.Dzaks)
                    .AsNoTracking()
                    .Where(product => !product.Disabled && !product.CreatedForDirectSale);
                productsQuery = warehouseFilter.ApplyToProducts(productsQuery);
                productsQuery = ApplyInventoryTypeFilter(productsQuery, typeFilter.IncludeUnit, typeFilter.IncludeM2);

                var tepisi = await productsQuery.ToListAsync();

                var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                    tepisi.Where(product => product.PoMjeri).Select(product => product.Id));

                var groupedRows = tepisi
                    .GroupBy(product => new
                    {
                        ProductNumber = product.ProductNumber ?? string.Empty,
                        Name = product.Name ?? string.Empty,
                        Model = product.Model ?? string.Empty,
                        Color = product.Color ?? string.Empty
                    })
                    .Select(group => new GroupedQrCodeRowViewModel
                    {
                        ProductIds = group.Select(product => product.Id).ToList(),
                        RawProductNumber = group.Key.ProductNumber,
                        RawName = group.Key.Name,
                        RawModel = group.Key.Model,
                        RawColor = group.Key.Color,
                        ProductNumber = TextEncodingHelper.Decode(group.Key.ProductNumber) ?? string.Empty,
                        Name = TextEncodingHelper.Decode(group.Key.Name) ?? string.Empty,
                        Model = TextEncodingHelper.Decode(group.Key.Model) ?? string.Empty,
                        Color = TextEncodingHelper.Decode(group.Key.Color) ?? string.Empty,
                        TotalQuantity = group.Sum(item => DzakHelper.CalculateEffectiveQuantity(item.Quantity, item.Dzaks)),
                        ReservedQuantity = group.Sum(item => item.ReservedQuantity),
                        TotalQuantityPerM2 = group
                            .Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri))
                            .Sum(item => DzakHelper.CalculateEffectiveQuantity(item.Quantity, item.Dzaks)),
                        TotalQuantityPerUnit = group
                            .Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri))
                            .Sum(item => DzakHelper.CalculateEffectiveQuantity(item.Quantity, item.Dzaks)),
                        TotalM2 = group.Sum(item =>
                            PoMjeriHelper.CalculateInventoryDisplayM2Total(
                                item,
                                remainingLengths,
                                DzakHelper.CalculateEffectiveQuantity(item.Quantity, item.Dzaks)) ?? 0m),
                        IsPoMjeriGroup = group.All(item => item.PoMjeri)
                    })
                    .OrderBy(group => group.ProductNumber)
                    .ThenBy(group => group.Name)
                    .ThenBy(group => group.Model)
                    .ThenBy(group => group.Color)
                    .ToList();

                return View(new GroupedQrCodesViewModel
                {
                    Groups = groupedRows
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading grouped QR codes inventory view.");
                return RedirectToAction("Index", "Home");
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> GenerateProductCatalog(
            [FromBody] ProductCatalogRequest? request,
            CancellationToken cancellationToken)
        {
            var productName = request?.ProductName?.Trim();
            if (string.IsNullOrWhiteSpace(productName))
            {
                return BadRequest(new
                {
                    message = GetLocalizedText(
                        "SelectProductForCatalog",
                        "Choose a product name before creating a catalog.")
                });
            }

            try
            {
                var warehouseFilter = WarehouseReportFilter.FromInputs(request?.IncludeKasmir, request?.IncludeNagrada);
                var typeFilter = NormalizeInventoryTypeFilter(request?.IncludeUnit, request?.IncludeM2);
                var productsQuery = _context.Tepisi
                    .Include(product => product.Dzaks)
                    .Include(product => product.ProductImages)
                    .AsNoTracking()
                    .Where(product => !product.Disabled && !product.CreatedForDirectSale);
                productsQuery = warehouseFilter.ApplyToProducts(productsQuery);
                productsQuery = ApplyInventoryTypeFilter(productsQuery, typeFilter.IncludeUnit, typeFilter.IncludeM2);

                var matchingProducts = (await productsQuery.ToListAsync(cancellationToken))
                    .Where(product => string.Equals(
                        TextEncodingHelper.Decode(product.Name)?.Trim(),
                        productName,
                        StringComparison.CurrentCultureIgnoreCase))
                    .ToList();

                if (matchingProducts.Count == 0)
                {
                    return BadRequest(new
                    {
                        message = GetLocalizedText(
                            "NoAvailableCatalogProducts",
                            "Catalog cannot be created because no available products match the selected product name, warehouses, and product types.")
                    });
                }

                var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                    matchingProducts.Where(product => product.PoMjeri).Select(product => product.Id));

                var availableProducts = matchingProducts
                    .Where(product =>
                    {
                        var availableQuantity = CalculateAvailableQuantity(product, product.Dzaks);
                        if (availableQuantity < 1)
                        {
                            return false;
                        }

                        return !product.PoMjeri ||
                            (PoMjeriHelper.CalculateInventoryDisplayM2Total(product, remainingLengths, availableQuantity) ?? 0m) > 0m;
                    })
                    .ToList();

                if (availableProducts.Count == 0)
                {
                    return BadRequest(new
                    {
                        message = GetLocalizedText(
                            "NoAvailableCatalogProducts",
                            "Catalog cannot be created because no available products match the selected product name, warehouses, and product types.")
                    });
                }

                var catalogGroups = availableProducts
                    .GroupBy(product => new
                    {
                        Model = TextEncodingHelper.Decode(product.Model)?.Trim() ?? string.Empty,
                        Color = TextEncodingHelper.Decode(product.Color)?.Trim() ?? string.Empty
                    })
                    .Select(group => new ProductCatalogGroup
                    {
                        Model = group.Key.Model,
                        Color = group.Key.Color,
                        AvailableSizes = group
                            .Select(product => product.PoMjeri && remainingLengths.TryGetValue(product.Id, out var remainingLength)
                                ? PoMjeriHelper.FormatRemainingSize(product.Width, remainingLength)
                                : FormatInventorySize(product))
                            .Where(size => !string.IsNullOrWhiteSpace(size))
                            .Distinct(StringComparer.CurrentCultureIgnoreCase)
                            .OrderBy(size => size, StringComparer.CurrentCultureIgnoreCase)
                            .ToList(),
                        ImageUrls = group
                            .SelectMany(product => product.ProductImages)
                            .Where(image =>
                                !image.Disabled &&
                                string.Equals(image.MediaType, "image", StringComparison.OrdinalIgnoreCase) &&
                                ProductMediaFolders.IsInventoryGalleryMedia(image.CloudinaryPublicId) &&
                                !string.IsNullOrWhiteSpace(image.Url))
                            .OrderByDescending(image => image.IsPrimary)
                            .ThenBy(image => image.SortOrder)
                            .ThenBy(image => image.Id)
                            .Select(image => image.Url)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList()
                    })
                    .Where(group => group.ImageUrls.Count > 0)
                    .OrderBy(group => group.Model, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(group => group.Color, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                if (catalogGroups.Count == 0)
                {
                    return BadRequest(new
                    {
                        message = GetLocalizedText(
                            "NoCatalogImages",
                            "Catalog cannot be created because none of the available model/color groups for the selected product has gallery images.")
                    });
                }

                var catalog = new ProductCatalogDocument
                {
                    Title = GetLocalizedText("Catalog", "Catalog"),
                    ProductName = productName,
                    ModelLabel = GetLocalizedText("Model", "Model"),
                    ColorLabel = GetLocalizedText("Color", "Color"),
                    AvailableLabel = GetLocalizedText("Available", "Available"),
                    Groups = catalogGroups
                };
                var pdfBytes = await _productCatalogPdfService.GenerateAsync(catalog, cancellationToken);
                return File(pdfBytes, "application/pdf", _productCatalogPdfService.GetFileName(productName));
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499);
            }
            catch (InvalidOperationException exception)
            {
                _logger.LogWarning(exception, "Catalog PDF could not be generated for product name {ProductName}.", productName);
                return BadRequest(new
                {
                    message = GetLocalizedText(
                        "NoCatalogImages",
                        "Catalog cannot be created because none of the available model/color groups for the selected product has gallery images.")
                });
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Error generating catalog PDF for product name {ProductName}.", productName);
                return StatusCode(StatusCodes.Status500InternalServerError, new
                {
                    message = GetLocalizedText("ErrorExportingPdf", "An error occurred while exporting PDF.")
                });
            }
        }

        [Authorize(Roles = "admin,superadmin")]
        public Task<IActionResult> KasmirWarehouse(bool? includeUnit, bool? includeM2)
        {
            return BuildWarehouseGroupedInventoryAsync(
                Tepih.KasmirWarehouseValue,
                AppResource.KasmirWarehouse,
                includeUnit,
                includeM2);
        }

        [Authorize(Roles = "admin,superadmin")]
        public Task<IActionResult> NagradaWarehouse(bool? includeUnit, bool? includeM2)
        {
            return BuildWarehouseGroupedInventoryAsync(
                Tepih.NagradaWarehouseValue,
                AppResource.NagradaWarehouse,
                includeUnit,
                includeM2);
        }

        [Authorize(Roles = "admin,superadmin")]
        public Task<IActionResult> WarehouseList(string? warehouse, bool? includeUnit, bool? includeM2)
        {
            if (string.Equals(warehouse?.Trim(), Tepih.KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase))
            {
                return BuildWarehouseInventoryListAsync(Tepih.KasmirWarehouseValue, includeUnit, includeM2);
            }

            if (string.Equals(warehouse?.Trim(), Tepih.NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase))
            {
                return BuildWarehouseInventoryListAsync(Tepih.NagradaWarehouseValue, includeUnit, includeM2);
            }

            return Task.FromResult<IActionResult>(NotFound());
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> WarehouseProductNumberSummary(string? warehouse, bool? includeUnit, bool? includeM2)
        {
            if (!Tepih.TryNormalizeWarehouse(warehouse, out var normalizedWarehouse) || string.IsNullOrWhiteSpace(normalizedWarehouse))
            {
                return NotFound();
            }

            try
            {
                var summary = await GetWarehouseProductNumberSummaryAsync(normalizedWarehouse, includeUnit, includeM2);
                return View("WarehouseProductNumberSummary", summary);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading product-number inventory summary for warehouse {Warehouse}.", normalizedWarehouse);
                return RedirectToAction("Index", "Home");
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ExportWarehouseProductNumberSummaryToExcel(string? warehouse, bool? includeUnit, bool? includeM2)
        {
            if (!Tepih.TryNormalizeWarehouse(warehouse, out var normalizedWarehouse) || string.IsNullOrWhiteSpace(normalizedWarehouse))
            {
                return NotFound();
            }

            try
            {
                var summary = await GetWarehouseProductNumberSummaryAsync(normalizedWarehouse, includeUnit, includeM2);
                var resourceManager = AppResource.ResourceManager;
                var productNumberQuantityText = $"{AppResource.ProductNumber} + {AppResource.QuantityOrM2}";
                var listText = GetLocalizedText("List", "List");
                var piecesAbbreviation = AppResource.PiecesAbbreviation;

                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(listText);
                const int columnCount = 2;
                const int headerRow = 3;
                const int dataStartRow = headerRow + 1;

                worksheet.Range(1, 1, 1, columnCount).Merge().Value = $"{normalizedWarehouse} {productNumberQuantityText}";
                worksheet.Range(1, 1, 1, columnCount).Style.Font.Bold = true;
                worksheet.Range(1, 1, 1, columnCount).Style.Font.FontSize = 14;
                worksheet.Range(1, 1, 1, columnCount).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                var headers = new[] { AppResource.ProductNumber, AppResource.QuantityOrM2 };
                for (var column = 1; column <= columnCount; column++)
                {
                    var cell = worksheet.Cell(headerRow, column);
                    cell.Value = headers[column - 1];
                    cell.Style.Font.Bold = true;
                    cell.Style.Fill.BackgroundColor = XLColor.LightGray;
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                }

                var currentRow = dataStartRow;
                foreach (var row in summary.ProductNumbers)
                {
                    worksheet.Cell(currentRow, 1).Value = row.ProductNumber;
                    var quantityCell = worksheet.Cell(currentRow, 2);
                    if (row.IsM2Only)
                    {
                        quantityCell.Value = row.TotalM2;
                        quantityCell.Style.NumberFormat.Format = "0.00\" m²\"";
                        quantityCell.Style.Font.FontColor = XLColor.Green;
                    }
                    else if (row.IsUnitOnly)
                    {
                        quantityCell.Value = row.Quantity;
                        quantityCell.Style.NumberFormat.Format = "0";
                    }
                    else
                    {
                        quantityCell.Value = $"{row.TotalM2:0.00} m² | {row.Quantity} {piecesAbbreviation}";
                    }

                    worksheet.Row(currentRow).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    worksheet.Row(currentRow).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    currentRow++;
                }

                var dataEndRow = currentRow - 1;
                if (dataEndRow >= headerRow)
                {
                    var tableRange = worksheet.Range(headerRow, 1, dataEndRow, columnCount);
                    tableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    tableRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                }

                worksheet.SheetView.FreezeRows(headerRow);
                worksheet.PageSetup.PageOrientation = XLPageOrientation.Portrait;
                worksheet.PageSetup.PaperSize = XLPaperSize.A5Paper;
                worksheet.PageSetup.CenterHorizontally = true;
                worksheet.PageSetup.SetRowsToRepeatAtTop(headerRow, headerRow);
                worksheet.PageSetup.FitToPages(1, 0);

                using var stream = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook);
                workbook.SaveAs(stream);

                var fileWarehouseName = string.Equals(normalizedWarehouse, Tepih.KasmirWarehouseValue, StringComparison.Ordinal)
                    ? "Kasmir"
                    : normalizedWarehouse;
                var fileName = BuildSafeExportFileName($"{fileWarehouseName} {productNumberQuantityText}", "xlsx");
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to export product-number inventory summary Excel for warehouse {Warehouse}.", normalizedWarehouse);
                return StatusCode(500, GetLocalizedText("ErrorExportingExcel", "An error occurred while exporting Excel."));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> SaveWarehousePurchasePrices([FromBody] WarehousePurchasePriceUpdateRequestViewModel request)
        {
            var errorMessage = await TrySaveWarehousePurchasePricesAsync(request?.Warehouse, request?.ProductGroups);
            if (errorMessage != null)
            {
                return BadRequest(new { success = false, message = errorMessage });
            }

            return Json(new
            {
                success = true,
                message = GetLocalizedText("PurchasePricesSaved", "Purchase prices were saved successfully.")
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public IActionResult ExportWarehouseInventoryListToExcel([FromBody] WarehouseInventoryListExcelExportRequestViewModel request)
        {
            if (!Tepih.TryNormalizeWarehouse(request?.Warehouse, out var warehouse) || string.IsNullOrWhiteSpace(warehouse))
            {
                return BadRequest(GetLocalizedText("InvalidWarehouse", "Warehouse must be Kašmir or Nagrada."));
            }

            var rows = (request.Rows ?? new List<WarehouseInventoryListExcelExportRowViewModel>())
                .Where(row =>
                    !string.IsNullOrWhiteSpace(row.ProductNumber) &&
                    !string.IsNullOrWhiteSpace(row.ProductName) &&
                    row.QuantityOrM2 >= 0m &&
                    (!row.PurchasePrice.HasValue || row.PurchasePrice.Value >= 0m))
                .ToList();
            if (rows.Count == 0)
            {
                return BadRequest(GetLocalizedText("NoProductsToExport", "No products to export."));
            }

            try
            {
                var listText = GetLocalizedText("List", "List");
                var purchasePriceText = GetLocalizedText("PurchasePrice", "Purchase Price");
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(listText);
                const int columnCount = 9;
                const int headerRow = 3;
                const int dataStartRow = headerRow + 1;

                worksheet.Range(1, 1, 1, columnCount).Merge().Value = $"{warehouse} {listText}";
                worksheet.Range(1, 1, 1, columnCount).Style.Font.Bold = true;
                worksheet.Range(1, 1, 1, columnCount).Style.Font.FontSize = 14;
                worksheet.Range(1, 1, 1, columnCount).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                var headers = new[]
                {
                    AppResource.ProductNumber,
                    AppResource.Name,
                    AppResource.QuantityOrM2,
                    purchasePriceText,
                    AppResource.Price,
                    AppResource.DiscountedPrice,
                    purchasePriceText,
                    AppResource.Price,
                    AppResource.DiscountedPrice
                };
                for (var column = 1; column <= columnCount; column++)
                {
                    var cell = worksheet.Cell(headerRow, column);
                    cell.Value = headers[column - 1];
                    cell.Style.Font.Bold = true;
                    cell.Style.Fill.BackgroundColor = XLColor.LightGray;
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    cell.Style.Alignment.WrapText = true;
                }

                var currentRow = dataStartRow;
                foreach (var row in rows)
                {
                    worksheet.Cell(currentRow, 1).Value = row.ProductNumber!.Trim();
                    worksheet.Cell(currentRow, 2).Value = row.ProductName!.Trim();
                    worksheet.Cell(currentRow, 3).Value = row.QuantityOrM2;
                    worksheet.Cell(currentRow, 3).Style.NumberFormat.Format = row.IsM2LikeGroup ? "0.00\" m²\"" : "0";
                    worksheet.Cell(currentRow, 3).Style.Font.FontColor = row.IsM2LikeGroup ? XLColor.Green : XLColor.Black;
                    worksheet.Cell(currentRow, 4).Style.NumberFormat.Format = "0.00\"€\"";
                    if (row.PurchasePrice is > 0m)
                    {
                        worksheet.Cell(currentRow, 4).Value = row.PurchasePrice.Value;
                    }
                    worksheet.Cell(currentRow, 5).Value = row.Price;
                    worksheet.Cell(currentRow, 6).Value = row.DiscountedPrice;
                    worksheet.Cell(currentRow, 7).FormulaA1 = $"C{currentRow}*D{currentRow}";
                    worksheet.Cell(currentRow, 8).FormulaA1 = $"C{currentRow}*E{currentRow}";
                    worksheet.Cell(currentRow, 9).FormulaA1 = $"C{currentRow}*F{currentRow}";

                    for (var column = 5; column <= columnCount; column++)
                    {
                        worksheet.Cell(currentRow, column).Style.NumberFormat.Format = "0.00\"€\"";
                    }
                    worksheet.Cell(currentRow, 6).Style.Font.Bold = true;
                    worksheet.Cell(currentRow, 9).Style.Font.Bold = true;

                    worksheet.Row(currentRow).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    worksheet.Row(currentRow).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    currentRow++;
                }

                var dataEndRow = currentRow - 1;
                var totalsRow = currentRow;
                worksheet.Range(totalsRow, 1, totalsRow, 6).Merge().Value = AppResource.Total;
                worksheet.Range(totalsRow, 1, totalsRow, 6).Style.Font.Bold = true;
                worksheet.Range(totalsRow, 1, totalsRow, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                for (var column = 7; column <= columnCount; column++)
                {
                    var cell = worksheet.Cell(totalsRow, column);
                    cell.FormulaA1 = $"SUM({worksheet.Cell(dataStartRow, column).Address}:{worksheet.Cell(dataEndRow, column).Address})";
                    cell.Style.Font.Bold = true;
                    cell.Style.NumberFormat.Format = "0.00\"€\"";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                }

                var tableRange = worksheet.Range(headerRow, 1, totalsRow, columnCount);
                tableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                tableRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                worksheet.Range(headerRow, 7, totalsRow, 7).Style.Border.LeftBorder = XLBorderStyleValues.Medium;
                worksheet.Range(totalsRow, 1, totalsRow, columnCount).Style.Fill.BackgroundColor = XLColor.LightGreen;
                worksheet.SheetView.FreezeRows(headerRow);
                worksheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
                worksheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
                worksheet.PageSetup.SetRowsToRepeatAtTop(headerRow, headerRow);
                worksheet.PageSetup.FitToPages(1, 0);

                using var stream = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook);
                workbook.SaveAs(stream);

                // Use an ASCII filename so browsers do not replace Kašmir's š in Content-Disposition.
                var fileWarehouseName = string.Equals(warehouse, Tepih.KasmirWarehouseValue, StringComparison.Ordinal)
                    ? "Kasmir"
                    : warehouse;
                var fileName = BuildSafeExportFileName($"{fileWarehouseName} {listText}", "xlsx");
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to export warehouse inventory list Excel for warehouse {Warehouse}.", warehouse);
                return StatusCode(500, GetLocalizedText("ErrorExportingExcel", "An error occurred while exporting Excel."));
            }
        }

        private async Task<string?> TrySaveWarehousePurchasePricesAsync(
            string? requestedWarehouse,
            IEnumerable<WarehousePurchasePriceUpdateItemViewModel>? productGroups)
        {
            if (!Tepih.TryNormalizeWarehouse(requestedWarehouse, out var warehouse) || string.IsNullOrWhiteSpace(warehouse))
            {
                return GetLocalizedText("InvalidWarehouse", "Warehouse must be Kašmir or Nagrada.");
            }

            var requestedPrices = (productGroups ?? Enumerable.Empty<WarehousePurchasePriceUpdateItemViewModel>())
                .Where(item =>
                    !string.IsNullOrWhiteSpace(item.ProductNumber) &&
                    !string.IsNullOrWhiteSpace(item.ProductName))
                .Select(item => new
                {
                    Key = new WarehouseProductGroupKey(item.ProductNumber!.Trim(), item.ProductName!.Trim()),
                    item.PurchasePrice
                })
                .ToList();
            if (requestedPrices.Count == 0 || requestedPrices.Any(item => item.PurchasePrice < 0))
            {
                return GetLocalizedText("InvalidPurchasePrice", "Purchase price must be zero or greater.");
            }

            var requestedByGroup = requestedPrices
                .GroupBy(item => item.Key)
                .ToDictionary(group => group.Key, group => decimal.Round(group.Last().PurchasePrice, 2, MidpointRounding.AwayFromZero));

            var activeProductGroups = await _context.Tepisi
                .AsNoTracking()
                .Where(product =>
                    !product.Disabled &&
                    !product.CreatedForDirectSale &&
                    product.Warehouse == warehouse &&
                    !string.IsNullOrWhiteSpace(product.ProductNumber) &&
                    !string.IsNullOrWhiteSpace(product.Name))
                .Select(product => new
                {
                    ProductNumber = product.ProductNumber.Trim(),
                    ProductName = product.Name.Trim()
                })
                .Distinct()
                .ToListAsync();

            var activeProductGroupSet = activeProductGroups
                .Select(group => new WarehouseProductGroupKey(group.ProductNumber, group.ProductName))
                .ToHashSet();
            if (requestedByGroup.Keys.Any(key => !activeProductGroupSet.Contains(key)))
            {
                return GetLocalizedText("InvalidPurchasePrice", "Purchase price must be zero or greater.");
            }

            var existingPrices = await _context.WarehouseProductPurchasePrices
                .Where(price => price.Warehouse == warehouse)
                .ToListAsync();
            var existingByGroup = existingPrices.ToDictionary(
                price => new WarehouseProductGroupKey(price.ProductNumber, price.ProductName));

            foreach (var requestedPrice in requestedByGroup)
            {
                if (existingByGroup.TryGetValue(requestedPrice.Key, out var existingPrice))
                {
                    existingPrice.PurchasePrice = requestedPrice.Value;
                    continue;
                }

                _context.WarehouseProductPurchasePrices.Add(new WarehouseProductPurchasePrice
                {
                    Warehouse = warehouse,
                    ProductNumber = requestedPrice.Key.ProductNumber,
                    ProductName = requestedPrice.Key.ProductName,
                    PurchasePrice = requestedPrice.Value
                });
            }

            await _context.SaveChangesAsync();
            return null;
        }

        private async Task<WarehouseProductNumberSummaryViewModel> GetWarehouseProductNumberSummaryAsync(
            string warehouse,
            bool? includeUnit,
            bool? includeM2)
        {
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            var productsQuery = _context.Tepisi
                .Include(product => product.Dzaks)
                .AsNoTracking()
                .Where(product =>
                    !product.Disabled &&
                    !product.CreatedForDirectSale &&
                    product.Warehouse == warehouse &&
                    !string.IsNullOrWhiteSpace(product.ProductNumber));
            productsQuery = ApplyInventoryTypeFilter(productsQuery, typeFilter.IncludeUnit, typeFilter.IncludeM2);
            var products = await productsQuery.OrderBy(product => product.Id).ToListAsync();

            var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                products.Where(product => product.PoMjeri).Select(product => product.Id));

            var productNumbers = products
                .GroupBy(product => product.ProductNumber!.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    var m2Products = group
                        .Where(product => QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri))
                        .ToList();
                    var unitProducts = group
                        .Where(product => !QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri))
                        .ToList();

                    return new WarehouseProductNumberSummaryRowViewModel
                    {
                        ProductNumber = TextEncodingHelper.Decode(group.Key)?.Trim() ?? string.Empty,
                        Quantity = unitProducts.Sum(product => (long)DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)),
                        TotalM2 = m2Products.Sum(product => PoMjeriHelper.CalculateInventoryDisplayM2Total(
                            product,
                            remainingLengths,
                            DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)) ?? 0m),
                        HasM2Products = m2Products.Count > 0,
                        HasUnitProducts = unitProducts.Count > 0
                    };
                })
                .OrderBy(row => row.HasM2Products ? 0 : 1)
                .ThenBy(row => row.ProductNumber, ProductNumberNaturalComparer.Instance)
                .ToList();

            return new WarehouseProductNumberSummaryViewModel
            {
                Warehouse = warehouse,
                IncludeUnit = typeFilter.IncludeUnit,
                IncludeM2 = typeFilter.IncludeM2,
                ProductNumbers = productNumbers
            };
        }

        private async Task<IActionResult> BuildWarehouseInventoryListAsync(
            string warehouse,
            bool? includeUnit,
            bool? includeM2)
        {
            try
            {
                var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
                var productsQuery = _context.Tepisi
                    .Include(product => product.Dzaks)
                    .AsNoTracking()
                    .Where(product =>
                        !product.Disabled &&
                        !product.CreatedForDirectSale &&
                        product.Warehouse == warehouse);
                productsQuery = ApplyInventoryTypeFilter(productsQuery, typeFilter.IncludeUnit, typeFilter.IncludeM2);
                var products = await productsQuery.OrderBy(product => product.Id).ToListAsync();

                var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                    products.Where(product => product.PoMjeri).Select(product => product.Id));

                var productGroups = products
                    .Where(product =>
                        !string.IsNullOrWhiteSpace(product.ProductNumber) &&
                        !string.IsNullOrWhiteSpace(product.Name))
                    .GroupBy(product => new
                    {
                        ProductNumber = product.ProductNumber!.Trim(),
                        ProductName = product.Name!.Trim(),
                        ProductSize = ProductPriceGroupHelper.GetSizeKey(
                            product.PerM2,
                            product.PoMjeri,
                            product.Width,
                            product.Length)
                    })
                    .Select(group =>
                    {
                        // Match General Prices: per-unit sizes keep independent price groups.
                        var firstProduct = group.First();
                        var price = firstProduct.Price;
                        var isM2LikeGroup = group.All(product =>
                            QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri));
                        var displaySize = ProductPriceGroupHelper.GetDisplaySize(group.Key.ProductSize);

                        return new WarehouseInventoryListRowViewModel
                        {
                            StorageProductNumber = group.Key.ProductNumber,
                            StorageProductName = group.Key.ProductName,
                            ProductNumber = TextEncodingHelper.Decode(group.Key.ProductNumber)?.Trim() ?? string.Empty,
                            ProductName = displaySize == null
                                ? TextEncodingHelper.Decode(group.Key.ProductName)?.Trim() ?? string.Empty
                                : $"{TextEncodingHelper.Decode(group.Key.ProductName)?.Trim() ?? string.Empty} ({displaySize})",
                            Quantity = group.Sum(product => (long)DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)),
                            TotalM2 = isM2LikeGroup
                                ? group.Sum(product => PoMjeriHelper.CalculateInventoryDisplayM2Total(
                                    product,
                                    remainingLengths,
                                    DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)) ?? 0m)
                                : 0m,
                            IsM2LikeGroup = isM2LikeGroup,
                            // Purchase prices are entered for the current list/export only.
                            PurchasePrice = null,
                            Price = price,
                            DiscountedPrice = CalculateDiscountedPrice(price, firstProduct.GeneralRabat)
                        };
                    })
                    .OrderBy(group => group.ProductName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(group => group.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                return View("WarehouseInventoryList", new WarehouseInventoryListViewModel
                {
                    Warehouse = warehouse,
                    IncludeUnit = typeFilter.IncludeUnit,
                    IncludeM2 = typeFilter.IncludeM2,
                    ProductGroups = productGroups
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading inventory list for warehouse {Warehouse}.", warehouse);
                return RedirectToAction("Index", "Home");
            }
        }

        private static decimal CalculateDiscountedPrice(decimal price, decimal rabat) =>
            decimal.Round(price * (100 - rabat) / 100m, 2, MidpointRounding.AwayFromZero);

        private async Task<IActionResult> BuildWarehouseGroupedInventoryAsync(
            string warehouse,
            string title,
            bool? includeUnit,
            bool? includeM2)
        {
            try
            {
                var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
                ViewData["WarehouseGroupedInventoryTitle"] = title;
                ViewData["WarehouseGroupedInventoryIncludeUnit"] = typeFilter.IncludeUnit;
                ViewData["WarehouseGroupedInventoryIncludeM2"] = typeFilter.IncludeM2;

                var productsQuery = _context.Tepisi
                    .Include(product => product.Dzaks)
                    .AsNoTracking()
                    .Where(product =>
                        !product.Disabled &&
                        !product.CreatedForDirectSale &&
                        product.Warehouse == warehouse);
                productsQuery = ApplyInventoryTypeFilter(productsQuery, typeFilter.IncludeUnit, typeFilter.IncludeM2);

                var products = await productsQuery.ToListAsync();
                var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                    products.Where(product => product.PoMjeri).Select(product => product.Id));

                var groups = products
                    .GroupBy(product => new
                    {
                        ProductNumber = product.ProductNumber ?? string.Empty,
                        ProductName = product.Name ?? string.Empty
                    })
                    .Select(group => new WarehouseGroupedInventoryRowViewModel
                    {
                        ProductNumber = TextEncodingHelper.Decode(group.Key.ProductNumber)?.Trim() ?? string.Empty,
                        ProductName = TextEncodingHelper.Decode(group.Key.ProductName)?.Trim() ?? string.Empty,
                        TotalQuantityPerM2 = group
                            .Where(product => QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri))
                            .Sum(product => DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)),
                        TotalQuantityPerUnit = group
                            .Where(product => !QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri))
                            .Sum(product => DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)),
                        TotalM2 = group
                            .Where(product => QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri))
                            .Sum(product => PoMjeriHelper.CalculateInventoryDisplayM2Total(
                                product,
                                remainingLengths,
                                DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)) ?? 0m),
                        HasM2Products = group.Any(product => QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri)),
                        HasUnitProducts = group.Any(product => !QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri)),
                        IsPoMjeriGroup = group.All(product => product.PoMjeri)
                    })
                    .OrderBy(group => group.HasZeroQuantityOrM2 ? 1 : 0)
                    .ThenBy(group => group.HasM2Products ? 0 : 1)
                    .ThenBy(group => group.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(group => group.ProductName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                return View("WarehouseGroupedInventory", new WarehouseGroupedInventoryViewModel
                {
                    Warehouse = warehouse,
                    Groups = groups
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading grouped inventory for warehouse {Warehouse}.", warehouse);
                return RedirectToAction("Index", "Home");
            }
        }

        [HttpGet]
        public async Task<IActionResult> Pairs(string? name, string? model, string? color, bool submitted = false)
        {
            var userInventoryVisibility = await GetUserInventoryVisibilityAsync();
            var isUser = User.IsInRole("user");
            var viewModel = new PairsViewModel
            {
                Submitted = submitted,
                Filter = new PairsFilterViewModel
                {
                    Name = name?.Trim(),
                    Model = model?.Trim(),
                    Color = color?.Trim()
                }
            };

            await PopulatePairsOptionsAsync(viewModel, userInventoryVisibility);
            viewModel.GroupColumns = BuildPairsGroupingColumns(viewModel.Filter);

            if (!submitted)
            {
                return View(viewModel);
            }

            var normalizedName = TextEncodingHelper.NormalizeInput(name);
            var normalizedModel = TextEncodingHelper.NormalizeInput(model);
            var normalizedColor = TextEncodingHelper.NormalizeInput(color);

            if (string.IsNullOrWhiteSpace(normalizedName) &&
                string.IsNullOrWhiteSpace(normalizedModel) &&
                string.IsNullOrWhiteSpace(normalizedColor))
            {
                viewModel.ValidationMessage = @Inventar.Resources.Resource.AtLeastOneParam;
                return View(viewModel);
            }

            try
            {
                var query = _context.Tepisi
                    .Include(product => product.Dzaks)
                    .AsNoTracking()
                    .Where(product => !product.Disabled && !product.CreatedForDirectSale);
                query = userInventoryVisibility.ApplyToProducts(query);

                if (!string.IsNullOrWhiteSpace(normalizedName))
                {
                    query = query.Where(product => (product.Name ?? string.Empty).Trim() == normalizedName);
                }

                if (!string.IsNullOrWhiteSpace(normalizedModel))
                {
                    query = query.Where(product => (product.Model ?? string.Empty).Trim() == normalizedModel);
                }

                if (!string.IsNullOrWhiteSpace(normalizedColor))
                {
                    query = query.Where(product => (product.Color ?? string.Empty).Trim() == normalizedColor);
                }

                var products = (await query
                    .OrderBy(product => product.Name)
                    .ThenBy(product => product.Model)
                    .ThenBy(product => product.Color)
                    .ThenBy(product => product.Width)
                    .ThenBy(product => product.Length)
                    .ThenBy(product => product.Id)
                    .ToListAsync())
                    .Where(product => (isUser
                        ? DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks) - product.ReservedQuantity
                        : DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks)) >= 1)
                    .ToList();

                TextEncodingHelper.DecodeProductsForDisplay(products);

                var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                    products.Where(product => product.PoMjeri).Select(product => product.Id));

                var sizeRows = products
                    .Select(product =>
                    {
                        var remainingLength = product.PoMjeri && remainingLengths.TryGetValue(product.Id, out var length)
                            ? length
                            : product.Length ?? 0;

                        var displaySize = product.PoMjeri
                            ? PoMjeriHelper.FormatRemainingSize(product.Width, remainingLength)
                            : PoMjeriHelper.FormatSize(product.Width, product.Length);

                        return new PairsRowViewModel
                        {
                            ProductName = string.IsNullOrWhiteSpace(product.Name) ? "-" : product.Name,
                            Model = string.IsNullOrWhiteSpace(product.Model) ? "-" : product.Model,
                            Color = string.IsNullOrWhiteSpace(product.Color) ? "-" : product.Color,
                            Size = string.IsNullOrWhiteSpace(displaySize) ? "-" : displaySize,
                            Quantity = isUser
                                ? Math.Max(DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks) - product.ReservedQuantity, 0)
                                : DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks),
                            SortWidth = product.Width ?? 0,
                            SortLength = product.PoMjeri ? remainingLength : product.Length ?? 0
                        };
                    })
                    .GroupBy(row => new
                    {
                        row.ProductName,
                        row.Model,
                        row.Color,
                        row.Size,
                        row.SortWidth,
                        row.SortLength
                    })
                    .Select(group => new PairsRowViewModel
                    {
                        ProductName = group.Key.ProductName,
                        Model = group.Key.Model,
                        Color = group.Key.Color,
                        Size = group.Key.Size,
                        Quantity = group.Sum(item => item.Quantity),
                        SortWidth = group.Key.SortWidth,
                        SortLength = group.Key.SortLength
                    })
                    .OrderBy(row => row.ProductName)
                    .ThenBy(row => row.Model)
                    .ThenBy(row => row.Color)
                    .ThenBy(row => row.SortWidth)
                    .ThenBy(row => row.SortLength)
                    .ToList();

                viewModel.Rows = BuildPairsDisplayRows(sizeRows, viewModel.GroupColumns);

                return View(viewModel);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading inventory pairs view.");
                return RedirectToAction("Index", "Home");
            }
        }

        private async Task PopulatePairsOptionsAsync(
            PairsViewModel viewModel,
            UserInventoryVisibility userInventoryVisibility)
        {
            var productsQuery = _context.Tepisi
                .AsNoTracking()
                .Where(product => !product.Disabled && !product.CreatedForDirectSale);
            productsQuery = userInventoryVisibility.ApplyToProducts(productsQuery);

            var optionRows = await productsQuery
                .Select(product => new
                {
                    product.Name,
                    product.Model,
                    product.Color
                })
                .ToListAsync();

            viewModel.OptionRows = optionRows
                .Select(row => new InventoryFilterOptionRowViewModel
                {
                    Name = TextEncodingHelper.Decode(row.Name)?.Trim() ?? string.Empty,
                    Model = TextEncodingHelper.Decode(row.Model)?.Trim() ?? string.Empty,
                    Color = TextEncodingHelper.Decode(row.Color)?.Trim() ?? string.Empty
                })
                .Where(row =>
                    !string.IsNullOrWhiteSpace(row.Name) ||
                    !string.IsNullOrWhiteSpace(row.Model) ||
                    !string.IsNullOrWhiteSpace(row.Color))
                .GroupBy(row => new
                {
                    Name = NormalizeFilterOptionKey(row.Name),
                    Model = NormalizeFilterOptionKey(row.Model),
                    Color = NormalizeFilterOptionKey(row.Color)
                })
                .Select(group => group.First())
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Model, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Color, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            viewModel.NameOptions = viewModel.OptionRows
                .Select(row => row.Name)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .Cast<string>()
                .ToList();

            viewModel.ModelOptions = viewModel.OptionRows
                .Select(row => row.Model)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .Cast<string>()
                .ToList();

            viewModel.ColorOptions = viewModel.OptionRows
                .Select(row => row.Color)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .Cast<string>()
                .ToList();
        }

        private static List<PairsGroupingColumnViewModel> BuildPairsGroupingColumns(PairsFilterViewModel filter)
        {
            var hasName = !string.IsNullOrWhiteSpace(filter.Name);
            var hasModel = !string.IsNullOrWhiteSpace(filter.Model);
            var hasColor = !string.IsNullOrWhiteSpace(filter.Color);

            var definitions = new List<(string Key, string Header, bool IsProvided)>
            {
                ("name", Inventar.Resources.Resource.Name, hasName),
                ("model", "Model", hasModel),
                ("color", Inventar.Resources.Resource.Color, hasColor)
            };

            return definitions
                .OrderByDescending(definition => definition.IsProvided)
                .Select(definition => new PairsGroupingColumnViewModel
                {
                    Key = definition.Key,
                    Header = definition.Header
                })
                .ToList();
        }

        private static List<PairsDisplayRowViewModel> BuildPairsDisplayRows(
            IReadOnlyCollection<PairsRowViewModel> rows,
            IReadOnlyList<PairsGroupingColumnViewModel> groupColumns)
        {
            if (rows.Count == 0)
            {
                return new List<PairsDisplayRowViewModel>();
            }

            IOrderedEnumerable<PairsRowViewModel>? orderedRows = null;
            foreach (var column in groupColumns)
            {
                orderedRows = orderedRows == null
                    ? rows.OrderBy(row => GetPairsGroupValue(row, column.Key), StringComparer.CurrentCultureIgnoreCase)
                    : orderedRows.ThenBy(row => GetPairsGroupValue(row, column.Key), StringComparer.CurrentCultureIgnoreCase);
            }

            var orderedList = (orderedRows ?? rows.OrderBy(row => row.ProductName, StringComparer.CurrentCultureIgnoreCase))
                .ThenBy(row => row.SortWidth)
                .ThenBy(row => row.SortLength)
                .ThenBy(row => row.Size, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var displayRows = orderedList
                .Select(row => (
                    Data: row,
                    Display: new PairsDisplayRowViewModel
                    {
                        GroupCells = Enumerable.Repeat<PairsDisplayCellViewModel?>(null, groupColumns.Count).ToList(),
                        Size = row.Size,
                        Quantity = row.Quantity
                    }))
                .ToList();

            PopulatePairsDisplayCells(displayRows, groupColumns, 0, new int[groupColumns.Count]);
            ApplyPairsDetailHighlight(displayRows, groupColumns);
            return displayRows.Select(entry => entry.Display).ToList();
        }

        private static void PopulatePairsDisplayCells(
            List<(PairsRowViewModel Data, PairsDisplayRowViewModel Display)> rows,
            IReadOnlyList<PairsGroupingColumnViewModel> groupColumns,
            int level,
            int[] levelCounters)
        {
            if (level >= groupColumns.Count || rows.Count == 0)
            {
                return;
            }

            var groupedRows = rows
                .GroupBy(row => GetPairsGroupValue(row.Data, groupColumns[level].Key), StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            foreach (var group in groupedRows)
            {
                var rowEntries = group.ToList();
                var toneClass = levelCounters[level] % 2 == 0
                    ? "pairs-table__group-cell--tone-a"
                    : "pairs-table__group-cell--tone-b";

                rowEntries[0].Display.GroupCells[level] = new PairsDisplayCellViewModel
                {
                    Value = group.Key,
                    RowSpan = rowEntries.Count,
                    CssClass = $"pairs-table__group-cell pairs-table__group-cell--level-{level} {toneClass}{(level == 2 ? " pairs-table__group-cell--third-column-end" : string.Empty)}"
                };

                levelCounters[level]++;

                if (level == 0)
                {
                    rowEntries[0].Display.IsTopLevelStart = true;
                }

                if (level == 2)
                {
                    rowEntries[^1].Display.IsThirdColumnGroupEnd = true;
                }

                PopulatePairsDisplayCells(rowEntries, groupColumns, level + 1, levelCounters);
            }
        }

        private static void ApplyPairsDetailHighlight(
            List<(PairsRowViewModel Data, PairsDisplayRowViewModel Display)> rows,
            IReadOnlyList<PairsGroupingColumnViewModel> groupColumns)
        {
            if (rows.Count == 0 || groupColumns.Count == 0)
            {
                return;
            }

            var multiSizeGroupIndex = 0;

            foreach (var group in rows.GroupBy(
                         row => string.Join(
                             "\u001F",
                             groupColumns.Select(column => GetPairsGroupValue(row.Data, column.Key))),
                         StringComparer.CurrentCultureIgnoreCase))
            {
                var rowEntries = group.ToList();
                if (rowEntries.Count < 2)
                {
                    continue;
                }

                var detailCssClass = multiSizeGroupIndex % 2 == 0
                    ? "pairs-table__detail-cell--multi-a"
                    : "pairs-table__detail-cell--multi-b";

                foreach (var rowEntry in rowEntries)
                {
                    rowEntry.Display.DetailCssClass = detailCssClass;
                }

                multiSizeGroupIndex++;
            }
        }

        private static string GetPairsGroupValue(PairsRowViewModel row, string columnKey)
        {
            return columnKey switch
            {
                "name" => row.ProductName,
                "model" => row.Model,
                "color" => row.Color,
                _ => string.Empty
            };
        }

        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> QRCodesGroupedDetails(
            string productNumber,
            string name,
            string model,
            string color,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? includeUnit,
            bool? includeM2)
        {
            if (string.IsNullOrWhiteSpace(productNumber) ||
                string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(model) ||
                string.IsNullOrWhiteSpace(color))
            {
                return BadRequest("Group parameters are required.");
            }

            var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            SetGroupedInventoryFilterViewData(warehouseFilter, typeFilter.IncludeUnit, typeFilter.IncludeM2);

            var productsQuery = _context.Tepisi
                .Include(product => product.Dzaks)
                .AsNoTracking()
                .Where(product =>
                    !product.Disabled &&
                    !product.CreatedForDirectSale &&
                    product.ProductNumber == productNumber &&
                    product.Name == name &&
                    product.Model == model &&
                    product.Color == color);
            productsQuery = warehouseFilter.ApplyToProducts(productsQuery);
            productsQuery = ApplyInventoryTypeFilter(productsQuery, typeFilter.IncludeUnit, typeFilter.IncludeM2);

            var products = await productsQuery
                .OrderByDescending(product => product.Id)
                .ToListAsync();

            if (products.Count == 0)
            {
                return View(new GroupedQrCodeDetailsViewModel
                {
                    ProductNumber = productNumber,
                    Name = name,
                    Model = model,
                    Color = color,
                    Products = []
                });
            }

            TextEncodingHelper.DecodeProductsForDisplay(products);
            ViewBag.RemainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                products.Where(product => product.PoMjeri).Select(product => product.Id));

            var firstProduct = products[0];
            return View(new GroupedQrCodeDetailsViewModel
            {
                ProductNumber = firstProduct.ProductNumber ?? string.Empty,
                Name = firstProduct.Name ?? string.Empty,
                Model = firstProduct.Model ?? string.Empty,
                Color = firstProduct.Color ?? string.Empty,
                Products = products
            });
        }

        private static (bool IncludeUnit, bool IncludeM2) NormalizeInventoryTypeFilter(
            bool? includeUnit,
            bool? includeM2)
        {
            var showUnit = includeUnit ?? true;
            var showM2 = includeM2 ?? true;

            return !showUnit && !showM2
                ? (true, true)
                : (showUnit, showM2);
        }

        private static IQueryable<Tepih> ApplyInventoryTypeFilter(
            IQueryable<Tepih> products,
            bool includeUnit,
            bool includeM2)
        {
            if (includeUnit && includeM2)
            {
                return products;
            }

            return includeM2
                ? products.Where(product => product.PerM2 || product.PoMjeri)
                : products.Where(product => !product.PerM2 && !product.PoMjeri);
        }

        private void SetGroupedInventoryFilterViewData(
            WarehouseReportFilter warehouseFilter,
            bool includeUnit,
            bool includeM2)
        {
            ViewBag.GroupedIncludeKasmir = warehouseFilter.IncludeKasmir;
            ViewBag.GroupedIncludeNagrada = warehouseFilter.IncludeNagrada;
            ViewBag.GroupedIncludeUnit = includeUnit;
            ViewBag.GroupedIncludeM2 = includeM2;
        }

        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> Details(int id)
        {
            Tepih tepih = await _context.Tepisi
                .Include(t => t.Dzaks)
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == id);

            if (tepih == null)
            {
                _logger.LogError("Inventory Details: No product was found matching this ID: {id}", id);
                return NotFound("No product was found with this ID!");
            }

            TextEncodingHelper.DecodeProductForDisplay(tepih);
            var dzaks = tepih.Dzaks
                .OrderByDescending(dzak => dzak.Quantity)
                .ThenByDescending(dzak => dzak.Sacks)
                .ToList();

            return View(new InventoryItemDetailsViewModel
            {
                Id = tepih.Id,
                Name = tepih.Name,
                ProductNumber = tepih.ProductNumber,
                Model = tepih.Model,
                BroaderCategory = tepih.BroaderCategory,
                NarrowerCategory = tepih.NarrowerCategory,
                Shape = tepih.Shape,
                Warehouse = tepih.Warehouse,
                DateTime = tepih.DateTime,
                QRCodeUrl = tepih.QRCodeUrl,
                Quantity = DzakHelper.CalculateEffectiveQuantity(tepih.Quantity, dzaks),
                ReservedQuantity = tepih.ReservedQuantity,
                QuantityLines = DzakHelper.BuildDetailsQuantityLines(tepih.Quantity, dzaks),
                Length = tepih.Length,
                Width = tepih.Width,
                Color = tepih.Color,
                Price = tepih.Price,
                GeneralRabat = tepih.GeneralRabat,
                PerM2 = tepih.PerM2,
                PoMjeri = tepih.PoMjeri,
                UnID = tepih.UnID,
                Description = tepih.Description
            });
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public IActionResult Create()
        {
            SetPendingBulkProductImportViewData();
            if (TempData[CreateFormStateTempDataKey] is string serializedDraft &&
                !string.IsNullOrWhiteSpace(serializedDraft))
            {
                try
                {
                    var draft = JsonConvert.DeserializeObject<CreateProductFormState>(serializedDraft);
                    if (draft != null)
                    {
                        SetCreateDzakRowsViewData(this, draft.DzakRows);
                        return View(BuildCreateFormModel(draft));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to restore InventoryItem/Create form state from TempData.");
                }
            }

            SetCreateDzakRowsViewData(this, null);
            return View(new Tepih
            {
                IsPublished = false,
                Price = 0m,
                Shape = Tepih.DefaultShapeValue
            });
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public IActionResult DownloadProductImportTemplate()
        {
            var workbook = _bulkProductExcelService.CreateTemplate();
            return File(
                workbook,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "Product-import-template.xlsx");
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ImportProductsFromExcel(IFormFile? file, CancellationToken cancellationToken)
        {
            if (file == null || file.Length == 0)
            {
                TempData["BulkImportErrors"] = GetLocalizedText(
                    "ExcelImportFileRequired",
                    "Choose an Excel file before starting the import.");
                return RedirectToAction(nameof(Create));
            }

            if (!string.Equals(System.IO.Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                TempData["BulkImportErrors"] = GetLocalizedText(
                    "ExcelImportInvalidFile",
                    "Upload the .xlsx template downloaded from this page.");
                return RedirectToAction(nameof(Create));
            }

            await using var uploadStream = file.OpenReadStream();
            using var fileStream = new MemoryStream();
            await uploadStream.CopyToAsync(fileStream, cancellationToken);
            var fileBytes = fileStream.ToArray();
            var preparation = await _bulkProductExcelService.PrepareAsync(
                new MemoryStream(fileBytes, writable: false),
                cancellationToken);
            if (!preparation.Success)
            {
                TempData["BulkImportErrors"] = string.Join(
                    Environment.NewLine,
                    preparation.Errors.Take(50));
                return RedirectToAction(nameof(Create));
            }

            if (preparation.Conflicts.Count > 0)
            {
                HttpContext.Session.Set(PendingBulkProductImportFileSessionKey, fileBytes);
                var token = Guid.NewGuid().ToString("N");
                HttpContext.Session.SetString(PendingBulkProductImportTokenSessionKey, token);
                HttpContext.Session.SetString(
                    PendingBulkProductImportConflictsSessionKey,
                    System.Text.Json.JsonSerializer.Serialize(preparation.Conflicts));
                SetPendingBulkProductImportViewData(preparation.Conflicts, token);
                SetCreateDzakRowsViewData(this, null);
                return View(nameof(Create), new Tepih
                {
                    IsPublished = false,
                    Price = 0m,
                    Shape = Tepih.DefaultShapeValue
                });
            }

            var result = await _bulkProductExcelService.ImportAsync(
                new MemoryStream(fileBytes, writable: false),
                cancellationToken);
            if (!result.Success || result.Archive == null)
            {
                TempData["BulkImportErrors"] = string.Join(
                    Environment.NewLine,
                    result.Errors.Take(50));
                return RedirectToAction(nameof(Create));
            }

            var archiveFileName = $"QRCodeLabels-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.zip";
            HttpContext.Session.Set(BulkProductImportArchiveSessionKey, result.Archive);
            HttpContext.Session.SetString(BulkProductImportArchiveFileNameSessionKey, archiveFileName);
            TempData["BulkImportSuccess"] = string.Format(
                GetLocalizedText(
                    "ExcelImportSucceeded",
                    "Import completed: {0} new products were created and {1} existing products were updated. The QR label ZIP will download automatically."),
                result.CreatedProductCount,
                result.UpdatedProductCount);
            TempData["BulkImportArchiveUrl"] = Url.Action(nameof(DownloadBulkProductLabels));
            return RedirectToAction(nameof(Create));
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ConfirmProductsFromExcel(
            BulkProductImportResolutionViewModel resolution,
            CancellationToken cancellationToken)
        {
            var pendingToken = HttpContext.Session.GetString(PendingBulkProductImportTokenSessionKey);
            var fileBytes = HttpContext.Session.Get(PendingBulkProductImportFileSessionKey);
            if (string.IsNullOrWhiteSpace(pendingToken) ||
                !string.Equals(pendingToken, resolution.Token, StringComparison.Ordinal) ||
                fileBytes == null ||
                fileBytes.Length == 0)
            {
                TempData["BulkImportErrors"] = "The pending Excel import has expired. Please upload the file again.";
                ClearPendingBulkProductImport();
                return RedirectToAction(nameof(Create));
            }

            var result = await _bulkProductExcelService.ImportAsync(
                new MemoryStream(fileBytes, writable: false),
                cancellationToken);
            if (!result.Success || result.Archive == null)
            {
                TempData["BulkImportErrors"] = string.Join(
                    Environment.NewLine,
                    result.Errors.Take(50));
                ClearPendingBulkProductImport();
                return RedirectToAction(nameof(Create));
            }

            ClearPendingBulkProductImport();
            var archiveFileName = $"QRCodeLabels-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.zip";
            HttpContext.Session.Set(BulkProductImportArchiveSessionKey, result.Archive);
            HttpContext.Session.SetString(BulkProductImportArchiveFileNameSessionKey, archiveFileName);
            TempData["BulkImportSuccess"] = string.Format(
                GetLocalizedText(
                    "ExcelImportSucceeded",
                    "Import completed: {0} new products were created and {1} existing products were updated. The QR label ZIP will download automatically."),
                result.CreatedProductCount,
                result.UpdatedProductCount);
            TempData["BulkImportArchiveUrl"] = Url.Action(nameof(DownloadBulkProductLabels));
            return RedirectToAction(nameof(Create));
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public IActionResult DownloadBulkProductLabels()
        {
            var archive = HttpContext.Session.Get(BulkProductImportArchiveSessionKey);
            if (archive == null || archive.Length == 0)
            {
                return NotFound(GetLocalizedText(
                    "ExcelImportArchiveUnavailable",
                    "The QR label ZIP is no longer available. Please import the file again."));
            }

            var fileName = HttpContext.Session.GetString(BulkProductImportArchiveFileNameSessionKey)
                ?? "QRCodeLabels.zip";
            return File(archive, "application/zip", fileName);
        }

        private void SetPendingBulkProductImportViewData()
        {
            if (TempData["BulkImportNeedsResolution"] == null)
            {
                return;
            }

            var serializedConflicts = HttpContext.Session.GetString(PendingBulkProductImportConflictsSessionKey);
            var token = HttpContext.Session.GetString(PendingBulkProductImportTokenSessionKey);
            if (string.IsNullOrWhiteSpace(serializedConflicts) || string.IsNullOrWhiteSpace(token))
            {
                return;
            }

            try
            {
                var conflicts = System.Text.Json.JsonSerializer.Deserialize<List<BulkProductImportConflict>>(serializedConflicts);
                if (conflicts is { Count: > 0 })
                {
                    SetPendingBulkProductImportViewData(conflicts, token);
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                _logger.LogWarning(ex, "Failed to restore pending bulk product import conflicts from session.");
                ClearPendingBulkProductImport();
            }
        }

        private void SetPendingBulkProductImportViewData(
            IReadOnlyList<BulkProductImportConflict> conflicts,
            string token)
        {
            ViewBag.BulkImportConflicts = conflicts;
            ViewBag.BulkImportToken = token;
        }

        private void ClearPendingBulkProductImport()
        {
            HttpContext.Session.Remove(PendingBulkProductImportFileSessionKey);
            HttpContext.Session.Remove(PendingBulkProductImportTokenSessionKey);
            HttpContext.Session.Remove(PendingBulkProductImportConflictsSessionKey);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Create(Tepih tepih, List<DzakFormRowViewModel>? dzakRows)
        {
            if (!TryValidateDzakRows(dzakRows, out var normalizedDzakRows, out var dzakErrorMessage))
            {
                TempData["MissingLengthWidth"] = dzakErrorMessage;
                SetCreateDzakRowsViewData(this, dzakRows);
                return View(tepih);
            }

            SetCreateDzakRowsViewData(this, normalizedDzakRows);

            NormalizeProductTextFields(tepih);
            if (string.IsNullOrWhiteSpace(tepih.Warehouse))
            {
                ModelState.AddModelError(
                    nameof(Tepih.Warehouse),
                    GetLocalizedText("WarehouseRequired", "Warehouse is required."));
            }
            else if (!Tepih.TryNormalizeWarehouse(tepih.Warehouse, out var normalizedWarehouse))
            {
                ModelState.AddModelError(
                    nameof(Tepih.Warehouse),
                    GetLocalizedText("InvalidWarehouse", "Warehouse must be Kašmir or Nagrada."));
            }
            else
            {
                tepih.Warehouse = normalizedWarehouse;
            }

            if (ModelState.IsValid)
            {
                tepih.IsPublished = false;
                tepih.BroaderCategory = ProductCategoryHelper.Normalize(tepih.BroaderCategory);
                tepih.NarrowerCategory = ProductCategoryHelper.Normalize(tepih.NarrowerCategory);
                if (tepih.PoMjeri)
                {
                    tepih.PerM2 = true;
                }

                if (tepih.PerM2 && (tepih.Width == null || tepih.Length == null))
                {
                    TempData["MissingLengthWidth"] = "Proizvod koji se prodaje po m² mora imati Dužinu i Širinu!";
                    return View(tepih);
                }
                if (!tepih.PerM2 && ((tepih.Width != null && tepih.Length == null) || (tepih.Width == null && tepih.Length != null)))
                {
                    TempData["MissingLengthWidth"] = "Proizvod koji se NE prodaje po m² može se kreirati bez Dužine i Širine ILI sa Dužinom i Širinom. (Nije dozvoljeno unijeti samo širinu ili samo dužinu)!";
                    return View(tepih);
                }
                if (tepih.PoMjeri && tepih.Quantity < 1)
                {
                    TempData["MissingLengthWidth"] = "Po mjeri proizvod mora imati količinu najmanje 1.";
                    return View(tepih);
                }
                if (tepih.PoMjeri && normalizedDzakRows.Count > 0)
                {
                    TempData["MissingLengthWidth"] = GetLocalizedText(
                        "SacksNotSupportedForPerMeasureProducts",
                        "Sacks are currently not supported for per-measure products.");
                    return View(tepih);
                }

                var time = DateTime.Now.ToString("dd-MMM-yyyy HH:mm:ss");

                try
                {
                    NormalizeProductIdentity(tepih);
                    await ApplyExistingPriceGroupDefaultsAsync(tepih);

                    if (tepih.PoMjeri)
                    {
                        var createdProducts = await CreatePoMjeriProductsAsync(tepih, time);
                        if (createdProducts.Count == 0)
                        {
                            return StatusCode(500, "Po mjeri proizvodi nisu kreirani.");
                        }

                        TempData["CreateSuccessMessage"] = $"Uspješno kreirano {createdProducts.Count} po mjeri proizvoda.";
                        TempData[CreateFormStateTempDataKey] = JsonConvert.SerializeObject(CaptureCreateFormState(tepih, normalizedDzakRows));
                        TempData["CreateQrPdfUrl"] = Url.Action(
                            "GenerateCloudinaryImagePdfBatch",
                            "Pdf",
                            new { ids = string.Join(",", createdProducts.Select(product => product.Id)) });

                        return RedirectToAction(nameof(Create));
                    }

                    var qrCodeUrl = await GenerateQrCodeUrlAsync(BuildQrCodeData(tepih));
                    var normalizedShape = string.IsNullOrWhiteSpace(tepih.Shape)
                        ? Tepih.DefaultShapeValue
                        : tepih.Shape;

                    var istiProizvod = await _context.Tepisi
                        .Where(c => c.Name == tepih.Name &&
                                    c.Model == tepih.Model &&
                                    c.ProductNumber == tepih.ProductNumber &&
                                    c.Length == tepih.Length &&
                                    c.Width == tepih.Width &&
                                    c.Color == tepih.Color &&
                                    (c.Shape ?? Tepih.DefaultShapeValue) == normalizedShape &&
                                    c.Warehouse == tepih.Warehouse &&
                                    c.PerM2 == tepih.PerM2 &&
                                    !c.PoMjeri &&
                                    c.Disabled == false)
                        .ToListAsync();

                    if (istiProizvod.Count == 1)
                    {
                        istiProizvod[0].Quantity += tepih.Quantity;
                        istiProizvod[0].Price = tepih.Price;
                        if (ProductCategoryHelper.ShouldUpgradePlaceholder(istiProizvod[0].BroaderCategory, tepih.BroaderCategory))
                        {
                            istiProizvod[0].BroaderCategory = tepih.BroaderCategory;
                        }

                        if (ProductCategoryHelper.ShouldUpgradePlaceholder(istiProizvod[0].NarrowerCategory, tepih.NarrowerCategory))
                        {
                            istiProizvod[0].NarrowerCategory = tepih.NarrowerCategory;
                        }
                        if (string.IsNullOrWhiteSpace(istiProizvod[0].Shape) && !string.IsNullOrWhiteSpace(tepih.Shape))
                        {
                            istiProizvod[0].Shape = tepih.Shape;
                        }
                        istiProizvod[0].OnlinePrice ??= istiProizvod[0].Price;
                        if (string.IsNullOrWhiteSpace(istiProizvod[0].Slug))
                        {
                            istiProizvod[0].Slug = await ProductSlugHelper.GenerateUniqueSlugAsync(
                                _context.Tepisi.AsQueryable(),
                                istiProizvod[0],
                                excludedProductId: istiProizvod[0].Id);
                        }
                        _tepihRepository.Update(istiProizvod[0]);
                        tepih.Id = istiProizvod[0].Id;
                        if (normalizedDzakRows.Count > 0)
                        {
                            await AddDzaksAsync(tepih.Id, normalizedDzakRows);
                        }

                        TempData["CreateSuccessMessage"] = normalizedDzakRows.Count > 0
                            ? GetLocalizedText(
                                "ExistingProductUpdatedAndSacksAdded",
                                "Existing product was updated and sacks were added successfully.")
                            : "Postojeći proizvod je pronađen i uspješno ažuriran.";
                    }
                    else
                    {
                        tepih.QRCodeUrl = qrCodeUrl;
                        tepih.DateTime = time;
                        tepih.Disabled = false;
                        tepih.OnlinePrice ??= tepih.Price;
                        tepih.Slug = await ProductSlugHelper.GenerateUniqueSlugAsync(
                            _context.Tepisi.AsQueryable(),
                            tepih);
                        _tepihRepository.Add(tepih);
                        if (normalizedDzakRows.Count > 0)
                        {
                            await AddDzaksAsync(tepih.Id, normalizedDzakRows);
                        }

                        TempData["CreateSuccessMessage"] = normalizedDzakRows.Count > 0
                            ? GetLocalizedText(
                                "ProductCreatedAndSacksAdded",
                                "Product was created successfully and sacks were added.")
                            : "Proizvod je uspješno kreiran.";
                    }

                    await _context.SaveChangesAsync();
                    TempData[CreateFormStateTempDataKey] = JsonConvert.SerializeObject(CaptureCreateFormState(tepih, normalizedDzakRows));
                    TempData["CreateQrPdfUrl"] = Url.Action("GenerateCloudinaryImagePdf", "Pdf", new { id = tepih.Id });
                    return RedirectToAction(nameof(Create));
                }
                catch(Exception ex)
                {
                    _logger.LogError(ex, "Error creating new product!");
                    return StatusCode(500, "An error occurred while creating new product!");
                }
            }
            return View(tepih);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> GenerateQRCode(string data)
        {
            if (string.IsNullOrWhiteSpace(data))
            {
                _logger.LogError("Data for writting QR code is missing");
                return BadRequest("QR code data must not be empty.");
            }

            try
            {
                var qrCodeUrl = await GenerateQrCodeUrlAsync(data);
                return Ok(new { url = qrCodeUrl });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "QR code generation/upload failed.");
                return StatusCode(500, "An error occurred while generating the QR code.");
            }
        }

        private async Task<string> GenerateQrCodeUrlAsync(string data)
        {
            var qrCodeWriter = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new QrCodeEncodingOptions
                {
                    Height = 250,
                    Width = 250,
                    Margin = 1,
                    // QR labels contain Serbian Latin characters, so the payload must not use
                    // ZXing's lossy legacy default character set.
                    CharacterSet = "UTF-8"
                }
            };

            var pixelData = qrCodeWriter.Write(data);

            using var bitmap = new Bitmap(pixelData.Width, pixelData.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var bitmapData = bitmap.LockBits(
                new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height),
                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                bitmap.PixelFormat);

            try
            {
                System.Runtime.InteropServices.Marshal.Copy(pixelData.Pixels, 0, bitmapData.Scan0, pixelData.Pixels.Length);
            }
            finally
            {
                bitmap.UnlockBits(bitmapData);
            }

            using var stream = new MemoryStream();
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            var qrCodeBytes = stream.ToArray();
            var fileName = $"{Guid.NewGuid():N}.png";

            try
            {
                using var uploadStream = new MemoryStream(qrCodeBytes);
                var uploadResult = await _photoService.UploadToCloudinary(fileName, uploadStream, "TepisiQRCodes");

                if (uploadResult?.SecureUrl != null && uploadResult.StatusCode == System.Net.HttpStatusCode.OK)
                {
                    return uploadResult.SecureUrl.ToString();
                }

                _logger.LogWarning(
                    "QR code upload returned an unexpected response for file {FileName}. Status: {StatusCode}, SecureUrl present: {HasSecureUrl}. Falling back to local storage.",
                    fileName,
                    uploadResult?.StatusCode,
                    uploadResult?.SecureUrl != null);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "QR code upload failed for file {FileName}. Falling back to local storage.", fileName);
            }

            return await SaveQrCodeLocallyAsync(fileName, qrCodeBytes);
        }

        private async Task<string> SaveQrCodeLocallyAsync(string fileName, byte[] qrCodeBytes)
        {
            if (string.IsNullOrWhiteSpace(_env.WebRootPath))
            {
                throw new InvalidOperationException("QR code save failed: web root path is not configured.");
            }

            var directoryPath = QrCodeStorageHelper.EnsureLocalDirectory(_env.WebRootPath);
            var filePath = System.IO.Path.Combine(directoryPath, fileName);
            await System.IO.File.WriteAllBytesAsync(filePath, qrCodeBytes);
            return QrCodeStorageHelper.BuildLocalUrl(fileName);
        }

        private static void NormalizeProductIdentity(Tepih tepih)
        {
            tepih.Name = (TextEncodingHelper.NormalizeInput(tepih.Name) ?? string.Empty).ToUpperInvariant();
            tepih.Model = (TextEncodingHelper.NormalizeInput(tepih.Model) ?? string.Empty).ToUpperInvariant();
            tepih.ProductNumber = (TextEncodingHelper.NormalizeInput(tepih.ProductNumber) ?? string.Empty).ToUpperInvariant();
            tepih.Color = (TextEncodingHelper.NormalizeInput(tepih.Color) ?? string.Empty).ToUpperInvariant();
        }

        // General Prices owns the price and default rabat for an existing price group.
        // New stock must inherit them instead of reintroducing a form default of 0.00.
        private async Task ApplyExistingPriceGroupDefaultsAsync(Tepih product)
        {
            var productNumber = product.ProductNumber?.Trim().ToUpperInvariant();
            var productName = product.Name?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(productNumber) || string.IsNullOrWhiteSpace(productName))
            {
                return;
            }

            var groupProducts = _context.Tepisi
                .AsNoTracking()
                .Where(candidate =>
                    !candidate.Disabled &&
                    !candidate.CreatedForDirectSale &&
                    candidate.ProductNumber != null &&
                    candidate.Name != null &&
                    candidate.ProductNumber.Trim().ToUpper() == productNumber &&
                    candidate.Name.Trim().ToUpper() == productName);

            if (ProductPriceGroupHelper.IsPerUnit(product.PerM2, product.PoMjeri))
            {
                groupProducts = groupProducts.Where(candidate => !candidate.PerM2 && !candidate.PoMjeri);
                groupProducts = product.Width.HasValue && product.Length.HasValue
                    ? groupProducts.Where(candidate =>
                        candidate.Width == product.Width && candidate.Length == product.Length)
                    : groupProducts.Where(candidate =>
                        !candidate.Width.HasValue || !candidate.Length.HasValue);
            }
            else
            {
                groupProducts = groupProducts.Where(candidate => candidate.PerM2 || candidate.PoMjeri);
            }

            var groupDefaults = await groupProducts
                .OrderBy(candidate => candidate.Id)
                .Select(candidate => new { candidate.Price, candidate.GeneralRabat })
                .FirstOrDefaultAsync();
            if (groupDefaults == null)
            {
                return;
            }

            product.Price = groupDefaults.Price;
            product.GeneralRabat = groupDefaults.GeneralRabat;
        }

        private static CreateProductFormState CaptureCreateFormState(Tepih tepih, IEnumerable<DzakFormRowViewModel>? dzakRows)
        {
            return new CreateProductFormState
            {
                ProductNumber = tepih.ProductNumber,
                Name = tepih.Name,
                Model = tepih.Model,
                BroaderCategory = tepih.BroaderCategory,
                NarrowerCategory = tepih.NarrowerCategory,
                Shape = tepih.Shape,
                Warehouse = tepih.Warehouse,
                Color = tepih.Color,
                Length = tepih.Length,
                Width = tepih.Width,
                Quantity = tepih.Quantity,
                Price = tepih.Price,
                Description = tepih.Description,
                PerM2 = tepih.PerM2,
                PoMjeri = tepih.PoMjeri,
                DzakRows = NormalizeDzakRows(dzakRows)
            };
        }

        private static Tepih BuildCreateFormModel(CreateProductFormState draft)
        {
            return new Tepih
            {
                ProductNumber = draft.ProductNumber ?? string.Empty,
                Name = draft.Name ?? string.Empty,
                Model = draft.Model ?? string.Empty,
                BroaderCategory = draft.BroaderCategory ?? string.Empty,
                NarrowerCategory = draft.NarrowerCategory ?? string.Empty,
                Shape = draft.Shape ?? Tepih.DefaultShapeValue,
                Warehouse = draft.Warehouse,
                Color = draft.Color ?? string.Empty,
                Length = draft.Length,
                Width = draft.Width,
                Quantity = draft.Quantity,
                Price = draft.Price,
                Description = draft.Description,
                PerM2 = draft.PerM2,
                PoMjeri = draft.PoMjeri,
                IsPublished = false
            };
        }

        private sealed class CreateProductFormState
        {
            public string? ProductNumber { get; set; }
            public string? Name { get; set; }
            public string? Model { get; set; }
            public string? BroaderCategory { get; set; }
            public string? NarrowerCategory { get; set; }
            public string? Shape { get; set; }
            public string? Warehouse { get; set; }
            public string? Color { get; set; }
            public int? Length { get; set; }
            public int? Width { get; set; }
            public int Quantity { get; set; }
            public decimal Price { get; set; }
            public string? Description { get; set; }
            public bool PerM2 { get; set; }
            public bool PoMjeri { get; set; }
            public List<DzakFormRowViewModel> DzakRows { get; set; } = new();
        }

        private static string BuildQrCodeData(Tepih tepih)
        {
            var baseData = $"{tepih.Name}/{tepih.Model}/{tepih.ProductNumber}/{tepih.Width}/{tepih.Length}/{tepih.Color}/{tepih.PerM2}";

            return tepih.PoMjeri && !string.IsNullOrWhiteSpace(tepih.UnID)
                ? $"{baseData}/{tepih.UnID}"
                : baseData;
        }

        private static string BuildPoMjeriSlug(Tepih tepih)
        {
            return ProductSlugHelper.BuildDefaultSlug(tepih);
        }

        private async Task<string> GenerateUniqueUnIdAsync(ISet<string> reservedCodes)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var code = PoMjeriHelper.GenerateCandidateUnId();
                if (reservedCodes.Contains(code))
                {
                    continue;
                }

                var exists = await _context.Tepisi.AnyAsync(product => product.UnID == code);
                if (exists)
                {
                    continue;
                }

                reservedCodes.Add(code);
                return code;
            }

            throw new InvalidOperationException("Unable to generate a unique code for po mjeri product.");
        }

        private async Task<List<Tepih>> CreatePoMjeriProductsAsync(Tepih template, string createdAt)
        {
            var quantityToCreate = Math.Max(template.Quantity, 0);
            var reservedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reservedSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var imageSource = await _context.Tepisi
                .Include(product => product.ProductImages)
                .Where(product =>
                    !product.Disabled &&
                    product.PoMjeri &&
                    product.Name == template.Name &&
                    product.Model == template.Model &&
                    product.ProductNumber == template.ProductNumber &&
                    product.Width == template.Width &&
                    product.Length == template.Length &&
                    product.Color == template.Color)
                .OrderBy(product => product.Id)
                .FirstOrDefaultAsync(product => product.ProductImages.Any(image => !image.Disabled));

            var createdProducts = new List<Tepih>(quantityToCreate);

            for (var index = 0; index < quantityToCreate; index++)
            {
                var unId = await GenerateUniqueUnIdAsync(reservedCodes);
                var product = new Tepih
                {
                    Name = template.Name,
                    ProductNumber = template.ProductNumber,
                    Model = template.Model,
                    BroaderCategory = template.BroaderCategory,
                    NarrowerCategory = template.NarrowerCategory,
                    Shape = template.Shape,
                    Warehouse = template.Warehouse,
                    DateTime = createdAt,
                    Quantity = 1,
                    Length = template.Length,
                    Width = template.Width,
                    Color = template.Color,
                    Price = template.Price,
                    GeneralRabat = template.GeneralRabat,
                    OnlinePrice = template.OnlinePrice ?? template.Price,
                    PerM2 = true,
                    PoMjeri = true,
                    UnID = unId,
                    Description = template.Description,
                    ShortDescription = template.ShortDescription,
                    IsPublished = template.IsPublished,
                    Disabled = false
                };

                product.QRCodeUrl = await GenerateQrCodeUrlAsync(BuildQrCodeData(product));
                product.Slug = await ProductSlugHelper.GenerateUniqueSlugAsync(
                    _context.Tepisi.AsQueryable(),
                    product,
                    reservedSlugs: reservedSlugs);

                createdProducts.Add(product);
            }

            _context.Tepisi.AddRange(createdProducts);
            await _context.SaveChangesAsync();

            if (imageSource != null)
            {
                var sourceImages = imageSource.ProductImages
                    .Where(image => !image.Disabled)
                    .OrderBy(image => image.SortOrder)
                    .ToList();

                foreach (var targetProduct in createdProducts)
                {
                    foreach (var sourceImage in sourceImages)
                    {
                        _context.ProductImages.Add(new ProductImage
                        {
                            TepihId = targetProduct.Id,
                            CloudinaryPublicId = sourceImage.CloudinaryPublicId,
                            Url = sourceImage.Url,
                            ThumbnailUrl = sourceImage.ThumbnailUrl,
                            AltText = sourceImage.AltText,
                            MediaType = sourceImage.MediaType,
                            IsPrimary = sourceImage.IsPrimary,
                            SortOrder = sourceImage.SortOrder,
                            Disabled = false,
                            CreatedUtc = DateTime.UtcNow
                        });
                    }
                }

                await _context.SaveChangesAsync();
            }

            return createdProducts;
        }


        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> QRCodeScanning(int? id, int? liveCartDisplayId, CancellationToken cancellationToken)
        {
            if (liveCartDisplayId is int displayId)
            {
                var connection = await TryStartLiveCartDisplayAsync(displayId, cancellationToken);
                if (!connection.Success)
                {
                    TempData["ErrorMessage"] = connection.ErrorMessage;
                }
            }

            var scannedProds = GetScannedProducts();
            ViewBag.IsEditingReservation = SaleEditSession.Get(HttpContext.Session)?.IsReservation == true;
            var liveCartDisplayCode = HttpContext.Session.GetString(LiveCartDisplayCodeSessionKey);
            var liveCartDisplayDeviceId = HttpContext.Session.GetInt32(LiveCartDisplayDeviceSessionKey);
            if (_liveCartDisplayService.TryGetSnapshot(liveCartDisplayCode, out _) && liveCartDisplayDeviceId is int deviceId)
            {
                var displayName = await _context.LiveCartDisplayDevices
                    .AsNoTracking()
                    .Where(device => device.Id == deviceId)
                    .Select(device => device.DisplayName)
                    .SingleOrDefaultAsync();
                if (!string.IsNullOrWhiteSpace(displayName))
                {
                    ViewBag.LiveCartDisplayCode = liveCartDisplayCode;
                    ViewBag.LiveCartDisplayName = displayName;
                }
                else
                {
                    ClearLiveCartDisplaySession();
                }
            }
            else
            {
                ClearLiveCartDisplaySession();
            }
            return View(scannedProds);
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> GetAvailableLiveCartDisplays(CancellationToken cancellationToken)
        {
            var minimumLastSeenUtc = DateTime.UtcNow.AddSeconds(-35);
            var currentCode = HttpContext.Session.GetString(LiveCartDisplayCodeSessionKey);
            var devices = await _context.LiveCartDisplayDevices
                .AsNoTracking()
                .Where(device => device.PairedUtc != null &&
                                 device.DisplayName != null &&
                                 device.LastSeenUtc >= minimumLastSeenUtc)
                .OrderBy(device => device.DisplayName)
                .Select(device => new { device.Id, device.DisplayName })
                .ToListAsync(cancellationToken);

            return Json(devices.Select(device => new
            {
                device.Id,
                name = device.DisplayName,
                active = _liveCartDisplayService.IsDisplayActive(device.Id),
                available = !_liveCartDisplayService.IsDisplayActive(device.Id, currentCode)
            }));
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> StartLiveCartDisplay(int displayId, CancellationToken cancellationToken)
        {
            var connection = await TryStartLiveCartDisplayAsync(displayId, cancellationToken);
            if (!connection.Success)
            {
                return connection.IsBusy
                    ? Conflict(new { message = connection.ErrorMessage })
                    : NotFound(new { message = connection.ErrorMessage });
            }

            return Json(new
            {
                code = connection.Code,
                displayName = connection.DisplayName
            });
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult StopLiveCartDisplay(int? displayId = null)
        {
            if (displayId is int selectedDisplayId)
            {
                // This recovery action intentionally releases a TV even when the phone that
                // started its session was closed or is otherwise no longer accessible.
                _liveCartDisplayService.EndDisplaySession(selectedDisplayId);
            }
            else
            {
                EndActiveLiveCartDisplay();
            }

            return NoContent();
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult SyncLiveCartDisplay()
        {
            var code = HttpContext.Session.GetString(LiveCartDisplayCodeSessionKey);
            if (string.IsNullOrWhiteSpace(code) || !PublishLiveCartDisplay(code))
            {
                ClearLiveCartDisplaySession();
                return NotFound();
            }

            return NoContent();
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> ReturnOfProducts(bool resume = false)
        {
            if (!resume)
            {
                ProductReturnSession.Clear(HttpContext.Session);
            }

            var returnContext = ProductReturnSession.Get(HttpContext.Session) ?? new ProductReturnSessionContext();
            if (resume)
            {
                ProductReturnSession.Set(HttpContext.Session, returnContext);
            }

            var customers = await _context.Prodaje
                .AsNoTracking()
                .Where(sale => !sale.Disabled && !sale.IsReservation && !string.IsNullOrWhiteSpace(sale.CustomerFullName))
                .Select(sale => sale.CustomerFullName.Trim())
                .Distinct()
                .OrderBy(customer => customer)
                .ToListAsync();

            ViewBag.IsReturnMode = true;
            ViewBag.ReturnCustomerFullName = returnContext.CustomerFullName;
            ViewBag.ReturnCustomers = customers;
            ViewBag.IsEditingReservation = false;

            return View("QRCodeScanning", returnContext.Products
                .OrderByDescending(product => product.ActivityOrder)
                .ToList());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> SelectReturnCustomer(string? customerFullName, bool ajax = false)
        {
            var normalizedCustomer = customerFullName?.Trim();
            if (string.IsNullOrWhiteSpace(normalizedCustomer))
            {
                var message = GetLocalizedText(
                    "ReturnCustomerRequired",
                    "Choose a customer before scanning products.");
                if (ajax)
                {
                    return BadRequest(new { success = false, message });
                }

                TempData["ReturnError"] = message;
                return RedirectToAction(nameof(ReturnOfProducts));
            }

            var customerExists = await _context.Prodaje
                .AsNoTracking()
                .AnyAsync(sale =>
                    !sale.Disabled &&
                    !sale.IsReservation &&
                    sale.CustomerFullName.Trim().ToUpper() == normalizedCustomer.ToUpper());
            if (!customerExists)
            {
                var message = GetLocalizedText(
                    "ReturnCustomerNotFound",
                    "The selected customer does not have completed sales.");
                if (ajax)
                {
                    return BadRequest(new { success = false, message });
                }

                TempData["ReturnError"] = message;
                return RedirectToAction(nameof(ReturnOfProducts));
            }

            ProductReturnSession.Set(HttpContext.Session, new ProductReturnSessionContext
            {
                CustomerFullName = normalizedCustomer
            });

            if (ajax)
            {
                return Json(new { success = true, customerFullName = normalizedCustomer });
            }

            return RedirectToAction(nameof(ReturnOfProducts), new { resume = true });
        }

        private sealed record ReturnSaleCandidate(
            DateTime SaleTime,
            int AvailableQuantity);

        private async Task<List<ReturnSaleCandidate>> GetReturnSaleCandidatesAsync(
            int productId,
            ProductReturnSessionContext returnContext)
        {
            var customerKey = returnContext.CustomerFullName.Trim().ToUpperInvariant();
            var sales = await _context.Prodaje
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    !sale.IsReservation &&
                    sale.TepihId == productId &&
                    sale.Quantity > 0 &&
                    sale.CustomerFullName.Trim().ToUpper() == customerKey)
                .OrderByDescending(sale => sale.VrijemeProdaje)
                .ThenByDescending(sale => sale.Id)
                .ToListAsync();

            return sales
                .GroupBy(sale => sale.VrijemeProdaje)
                .Select(group => new ReturnSaleCandidate(
                    group.Key,
                    group.Sum(sale => sale.Quantity) -
                    returnContext.Products
                        .Where(product =>
                            product.Id == productId &&
                            product.ReturnSourceSaleTime == group.Key)
                        .Sum(product => product.Quantity)))
                .Where(candidate => candidate.AvailableQuantity > 0)
                .OrderByDescending(candidate => candidate.SaleTime)
                .ToList();
        }

        private async Task<object> BuildReturnSaleSelectionResponseAsync(
            Tepih product,
            ProductReturnSessionContext returnContext)
        {
            var candidates = await GetReturnSaleCandidatesAsync(product.Id, returnContext);
            var refundLine = await BuildInventoryRefundReturnLineAsync(
                product,
                returnContext.CustomerFullName);

            var isEmployeeOnly = User.IsInRole("employee") &&
                !User.IsInRole("admin") &&
                !User.IsInRole("superadmin");
            var employeeCanViewSales = !isEmployeeOnly ||
                await _context.Users
                    .AsNoTracking()
                    .Where(user => user.Id == User.FindFirstValue(ClaimTypes.NameIdentifier))
                    .Select(user => user.CanViewSales)
                    .FirstOrDefaultAsync();

            return new
            {
                success = true,
                requiresReturnSaleSelection = true,
                productId = product.Id,
                productName = TextEncodingHelper.Decode(product.Name),
                canViewRefundAmounts = !isEmployeeOnly,
                refundUnitAmount = isEmployeeOnly ? (decimal?)null : DecimalPrecision.Round(refundLine.PriceTotal),
                candidates = candidates.Select(candidate => new
                {
                    saleTime = candidate.SaleTime.ToString("O", CultureInfo.InvariantCulture),
                    saleTimeDisplay = candidate.SaleTime.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.CurrentCulture),
                    availableQuantity = candidate.AvailableQuantity,
                    canViewSale = !isEmployeeOnly ||
                        (employeeCanViewSales && candidate.SaleTime.Date == DateTime.Today),
                    viewUrl = !isEmployeeOnly ||
                        (employeeCanViewSales && candidate.SaleTime.Date == DateTime.Today)
                        ? Url.Action("Details", "Sales", new
                        {
                            customer = returnContext.CustomerFullName,
                            saleTime = candidate.SaleTime,
                            groupByDay = false,
                            detailsView = "nested"
                        })
                        : null
                })
            };
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> ProcessReturnQRCode(string data)
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            if (returnContext == null || string.IsNullOrWhiteSpace(returnContext.CustomerFullName))
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "ReturnCustomerRequired",
                        "Choose a customer before returning products.")
                });
            }

            try
            {
                var matchingProducts = await FindProductsByQrDataAsync(data.Split("/"));
                if (matchingProducts.Count == 0)
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
                }

                // A return can now be recorded without changing an original sale, so every
                // QR-code match remains a valid product choice even when it has no sale source.
                if (matchingProducts.Count > 1)
                {
                    return Json(BuildQrProductSelectionResponse(matchingProducts));
                }

                return Json(await BuildReturnSaleSelectionResponseAsync(matchingProducts[0], returnContext));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Return QR code processing failed for QR code data {QrData}.", data);
                return StatusCode(500, Inventar.Resources.Resource.ErrorProcessingQR);
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> PrepareReturnProductSelection(int id)
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            if (returnContext == null || string.IsNullOrWhiteSpace(returnContext.CustomerFullName))
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "ReturnCustomerRequired",
                        "Choose a customer before returning products.")
                });
            }

            var product = await _context.Tepisi
                .Include(item => item.Dzaks)
                .FirstOrDefaultAsync(item => item.Id == id && !item.Disabled && !item.CreatedForDirectSale);
            if (product == null)
            {
                return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
            }

            return Json(await BuildReturnSaleSelectionResponseAsync(product, returnContext));
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> AddReturnProduct(int productId, DateTime saleTime)
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            if (returnContext == null || string.IsNullOrWhiteSpace(returnContext.CustomerFullName))
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "ReturnCustomerRequired",
                        "Choose a customer before returning products.")
                });
            }

            var customerKey = returnContext.CustomerFullName.Trim().ToUpperInvariant();
            var sourceSales = await _context.Prodaje
                .IgnoreQueryFilters()
                .Include(sale => sale.Tepih)
                .Where(sale =>
                    !sale.Disabled &&
                    !sale.IsReservation &&
                    sale.TepihId == productId &&
                    sale.VrijemeProdaje == saleTime &&
                    sale.Quantity > 0 &&
                    sale.CustomerFullName.Trim().ToUpper() == customerKey)
                .OrderBy(sale => sale.Id)
                .ToListAsync();

            var sourceSale = sourceSales.FirstOrDefault(sale =>
                sale.Quantity > returnContext.Products
                    .Where(product => product.ReturnSourceSaleId == sale.Id)
                    .Sum(product => product.Quantity));
            if (sourceSale?.Tepih == null)
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "NoEligibleSalesForReturn",
                        "This customer has no available completed sale containing this product.")
                });
            }

            var existingReturnLine = returnContext.Products.FirstOrDefault(product =>
                product.ReturnSourceSaleId == sourceSale.Id);
            if (existingReturnLine != null)
            {
                existingReturnLine.Quantity += 1;
                existingReturnLine.MaxAvailableQuantity = sourceSale.Quantity;
                RecalculateScannedProductTotals(existingReturnLine);
                MoveScannedProductToFront(returnContext.Products, existingReturnLine);
            }
            else
            {
                var product = sourceSale.Tepih;
                var width = PoMjeriHelper.GetEffectiveWidth(product, sourceSale);
                var length = PoMjeriHelper.GetEffectiveLength(product, sourceSale);
                var returnLine = new ScannedProductViewModel
                {
                    Id = product.Id,
                    ReturnSourceSaleId = sourceSale.Id,
                    ReturnSourceSaleTime = sourceSale.VrijemeProdaje,
                    ProductNumber = TextEncodingHelper.Decode(product.ProductNumber) ?? string.Empty,
                    Name = TextEncodingHelper.Decode(product.Name) ?? string.Empty,
                    Model = TextEncodingHelper.Decode(product.Model) ?? string.Empty,
                    Color = TextEncodingHelper.Decode(product.Color) ?? string.Empty,
                    Warehouse = product.Warehouse,
                    Width = width,
                    Length = length,
                    OriginalWidth = width,
                    OriginalLength = length,
                    ConsumedLengthPerUnit = sourceSale.ConsumedLength,
                    Quantity = 1,
                    MaxAvailableQuantity = sourceSale.Quantity,
                    Price = sourceSale.Price,
                    Rabat = sourceSale.Rabat,
                    GeneralRabat = product.GeneralRabat,
                    PerM2 = product.PerM2,
                    PoMjeri = product.PoMjeri,
                    M2PerUnit = PoMjeriHelper.CalculateM2PerUnit(product.PerM2, width, length),
                    ActivityOrder = NextScannedProductActivityOrder()
                };
                RecalculateScannedProductTotals(returnLine);
                InsertScannedProductAtFront(returnContext.Products, returnLine);
            }

            ProductReturnSession.Set(HttpContext.Session, returnContext);
            return Json(new { success = true });
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> AddInventoryRefundReturnProduct(int productId, int quantity)
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            if (returnContext == null || string.IsNullOrWhiteSpace(returnContext.CustomerFullName))
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "ReturnCustomerRequired",
                        "Choose a customer before returning products.")
                });
            }

            if (quantity < 1)
            {
                return Json(new { success = false, message = Inventar.Resources.Resource.InvalidQuantity });
            }

            var product = await _context.Tepisi
                .Include(item => item.Dzaks)
                .FirstOrDefaultAsync(item => item.Id == productId && !item.Disabled && !item.CreatedForDirectSale);
            if (product == null)
            {
                return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
            }

            var existingRefundLine = returnContext.Products.FirstOrDefault(item =>
                item.IsInventoryRefundReturn && item.Id == product.Id);
            if (existingRefundLine != null)
            {
                existingRefundLine.Quantity += quantity;
                RecalculateScannedProductTotals(existingRefundLine);
                MoveScannedProductToFront(returnContext.Products, existingRefundLine);
            }
            else
            {
                var refundLine = await BuildInventoryRefundReturnLineAsync(product, returnContext.CustomerFullName);
                refundLine.Quantity = quantity;
                RecalculateScannedProductTotals(refundLine);
                InsertScannedProductAtFront(returnContext.Products, refundLine);
            }

            ProductReturnSession.Set(HttpContext.Session, returnContext);
            return Json(new { success = true });
        }

        private async Task<ScannedProductViewModel> BuildInventoryRefundReturnLineAsync(
            Tepih product,
            string customerFullName)
        {
            var refundLine = await BuildRegularScannedProductAsync(product);
            refundLine.IsInventoryRefundReturn = true;
            refundLine.MaxAvailableQuantity = 0;
            refundLine.ConsumedLengthPerUnit = product.PoMjeri && product.Width.HasValue && product.Length.HasValue
                ? PoMjeriHelper.CalculateConsumedLengthPerUnit(
                    product.Width.Value,
                    product.Width.Value,
                    product.Length.Value)
                : null;
            await ApplyCustomerProductRabatsAsync(new[] { refundLine }, customerFullName, replaceCurrentRabats: true);
            RecalculateScannedProductTotals(refundLine);
            return refundLine;
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> UpdateReturnProductQuantity(string lineId, int quantity)
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            var returnLine = returnContext?.Products.FirstOrDefault(product =>
                string.Equals(product.LineId, lineId, StringComparison.OrdinalIgnoreCase));
            if (returnContext == null ||
                string.IsNullOrWhiteSpace(returnContext.CustomerFullName) ||
                returnLine == null)
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "InvalidReturnSelection",
                        "One of the selected products does not have a valid source sale.")
                });
            }

            if (quantity < 1)
            {
                return Json(new
                {
                    success = false,
                    message = Inventar.Resources.Resource.InvalidQuantity
                });
            }

            if (returnLine.IsInventoryRefundReturn)
            {
                returnLine.Quantity = quantity;
                RecalculateScannedProductTotals(returnLine);
                ProductReturnSession.Set(HttpContext.Session, returnContext);
                return Json(new
                {
                    success = true,
                    quantity = returnLine.Quantity,
                    maxQuantity = 0
                });
            }

            if (returnLine.ReturnSourceSaleId is not int sourceSaleId)
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "InvalidReturnSelection",
                        "One of the selected products does not have a valid source sale.")
                });
            }

            var customerKey = returnContext.CustomerFullName.Trim().ToUpperInvariant();
            var sourceSale = await _context.Prodaje
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(sale =>
                    sale.Id == sourceSaleId &&
                    !sale.Disabled &&
                    !sale.IsReservation &&
                    sale.TepihId == returnLine.Id &&
                    sale.Quantity > 0 &&
                    sale.CustomerFullName.Trim().ToUpper() == customerKey);

            if (sourceSale == null || quantity > sourceSale.Quantity)
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText(
                        "ReturnSaleChanged",
                        "The original sale changed. Refresh the return and try again.")
                });
            }

            returnLine.Quantity = quantity;
            returnLine.MaxAvailableQuantity = sourceSale.Quantity;
            RecalculateScannedProductTotals(returnLine);
            ProductReturnSession.Set(HttpContext.Session, returnContext);

            return Json(new
            {
                success = true,
                quantity = returnLine.Quantity,
                maxQuantity = returnLine.MaxAvailableQuantity
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult DeleteReturnProduct(string lineId)
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            if (returnContext != null)
            {
                returnContext.Products.RemoveAll(product =>
                    string.Equals(product.LineId, lineId, StringComparison.OrdinalIgnoreCase));
                ProductReturnSession.Set(HttpContext.Session, returnContext);
            }

            return RedirectToAction(nameof(ReturnOfProducts), new { resume = true });
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult ClearReturnProducts()
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            if (returnContext != null)
            {
                returnContext.Products.Clear();
                ProductReturnSession.Set(HttpContext.Session, returnContext);
            }

            return Json(new { redirectUrl = Url.Action(nameof(ReturnOfProducts), new { resume = true }) });
        }

        private static string SerializeReturnSaleSnapshot(Prodaja sale, Tepih product) =>
            JsonConvert.SerializeObject(new ReturnSaleSnapshot
            {
                TepihId = sale.TepihId,
                Quantity = sale.Quantity,
                CustomerFullName = sale.CustomerFullName,
                SaleTime = sale.VrijemeProdaje,
                Price = sale.Price,
                DirectSaleOriginalTotal = sale.DirectSaleOriginalTotal,
                Rabat = sale.Rabat,
                CustomWidth = sale.CustomWidth,
                CustomLength = sale.CustomLength,
                ConsumedLength = sale.ConsumedLength,
                PlannedPaymentType = sale.PlannedPaymentType,
                Seller = sale.Prodavac,
                DailySalesCompletionId = sale.DailySalesCompletionId,
                IsDiaryAlertEligible = sale.IsDiaryAlertEligible,
                Product = new ReturnProductSnapshot
                {
                    Name = product.Name,
                    ProductNumber = product.ProductNumber,
                    Model = product.Model,
                    BroaderCategory = product.BroaderCategory,
                    NarrowerCategory = product.NarrowerCategory,
                    Shape = product.Shape,
                    Warehouse = product.Warehouse,
                    DateTime = product.DateTime,
                    Color = product.Color,
                    Price = product.Price,
                    GeneralRabat = product.GeneralRabat,
                    PerM2 = product.PerM2,
                    PoMjeri = product.PoMjeri,
                    CreatedForDirectSale = product.CreatedForDirectSale,
                    IsLaterProduct = product.IsLaterProduct,
                    Description = product.Description,
                    Width = product.Width,
                    Length = product.Length
                }
            });

        private List<ReturnDzakAllocationSnapshot> RestoreReturnedDzakAllocations(
            Tepih product,
            ICollection<ProdajaDzakAllocation> sourceAllocations,
            int returnedQuantity)
        {
            var remainingToRestore = returnedQuantity;
            var restoredAllocations = new List<ProdajaDzakAllocation>();

            foreach (var sourceAllocation in sourceAllocations
                         .Where(allocation => allocation.Amount > 0)
                         .OrderBy(allocation => allocation.Id)
                         .ToList())
            {
                if (remainingToRestore == 0)
                {
                    break;
                }

                var restoredAmount = Math.Min(sourceAllocation.Amount, remainingToRestore);
                restoredAllocations.Add(new ProdajaDzakAllocation
                {
                    SourceDzakId = sourceAllocation.SourceDzakId,
                    Amount = restoredAmount,
                    SackCapacity = sourceAllocation.SackCapacity,
                    Warehouse = sourceAllocation.Warehouse
                });

                sourceAllocation.Amount -= restoredAmount;
                remainingToRestore -= restoredAmount;

                if (sourceAllocation.Amount == 0)
                {
                    _context.ProdajaDzakAllocations.Remove(sourceAllocation);
                }
            }

            if (remainingToRestore != 0)
            {
                throw new InvalidOperationException(
                    "The selected return quantity exceeds the original sack allocation.");
            }

            foreach (var allocationGroup in restoredAllocations
                         .Where(allocation => allocation.Amount > 0 && allocation.SackCapacity > 0)
                         .GroupBy(allocation => new
                         {
                             Warehouse = Tepih.TryNormalizeWarehouse(allocation.Warehouse, out var warehouse)
                                 ? warehouse
                                 : allocation.Warehouse?.Trim(),
                             allocation.SackCapacity
                         }))
            {
                var matchingDzaks = product.Dzaks
                    .Where(dzak =>
                        dzak.Sacks > 0 &&
                        dzak.Quantity > 0 &&
                        (dzak.SackCapacity > 0 ? dzak.SackCapacity : dzak.Quantity) == allocationGroup.Key.SackCapacity &&
                        string.Equals(
                            Tepih.TryNormalizeWarehouse(dzak.Warehouse, out var warehouse)
                                ? warehouse
                                : dzak.Warehouse?.Trim(),
                            allocationGroup.Key.Warehouse,
                            StringComparison.Ordinal))
                    .ToList();

                var restoredUnits = DzakHelper.CalculateUnits(matchingDzaks) +
                    allocationGroup.Sum(allocation => allocation.Amount);

                foreach (var dzak in matchingDzaks)
                {
                    product.Dzaks.Remove(dzak);
                    _context.Dzaks.Remove(dzak);
                }

                foreach (var restoredPart in DzakHelper.BuildRemainingParts(
                             allocationGroup.Key.SackCapacity,
                             restoredUnits))
                {
                    product.Dzaks.Add(new Dzak
                    {
                        TepihId = product.Id,
                        Sacks = restoredPart.Sacks,
                        Quantity = restoredPart.Quantity,
                        SackCapacity = allocationGroup.Key.SackCapacity,
                        Warehouse = allocationGroup.Key.Warehouse
                    });
                }
            }

            return restoredAllocations
                .Select(allocation => new ReturnDzakAllocationSnapshot
                {
                    SourceDzakId = allocation.SourceDzakId,
                    Amount = allocation.Amount,
                    SackCapacity = allocation.SackCapacity,
                    Warehouse = allocation.Warehouse
                })
                .ToList();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> CompleteProductReturn()
        {
            var returnContext = ProductReturnSession.Get(HttpContext.Session);
            if (returnContext == null ||
                string.IsNullOrWhiteSpace(returnContext.CustomerFullName) ||
                returnContext.Products.Count == 0)
            {
                TempData["ReturnError"] = GetLocalizedText(
                    "NoProductsSelectedForReturn",
                    "Add at least one product before completing the return.");
                return RedirectToAction(nameof(ReturnOfProducts), new { resume = true });
            }

            var customerKey = returnContext.CustomerFullName.Trim().ToUpperInvariant();
            var directSaleProductIds = new HashSet<int>();
            var returnedGroups = new Dictionary<DateTime, (int SaleId, string ProductName, string ProductNumber, int Quantity)>();
            var returnCompletedAt = DateTime.Now;
            var notificationCreatedUtc = DateTime.UtcNow;
            var returnBatchId = Guid.NewGuid();
            var returnedBy = User.Identity?.Name?.Trim();

            try
            {
                foreach (var returnLine in returnContext.Products)
                {
                    if (returnLine.Quantity <= 0)
                    {
                        throw new InvalidOperationException(
                            GetLocalizedText(
                                "InvalidReturnSelection",
                                "One of the selected products does not have a valid source sale."));
                    }

                    if (returnLine.IsInventoryRefundReturn)
                    {
                        var inventoryProduct = await _context.Tepisi
                            .Include(item => item.Dzaks)
                            .FirstOrDefaultAsync(item =>
                                item.Id == returnLine.Id &&
                                !item.Disabled &&
                                !item.CreatedForDirectSale);
                        if (inventoryProduct == null)
                        {
                            throw new InvalidOperationException(Inventar.Resources.Resource.ProductNotFound);
                        }

                        if (!inventoryProduct.PoMjeri)
                        {
                            inventoryProduct.Quantity += returnLine.Quantity;
                        }
                        else if (!returnLine.ConsumedLengthPerUnit.HasValue ||
                                 returnLine.ConsumedLengthPerUnit.Value <= 0)
                        {
                            throw new InvalidOperationException(
                                GetLocalizedText(
                                    "InvalidReturnSelection",
                                    "One of the selected products does not have a valid source sale."));
                        }

                        var refund = new CustomerProductRefund
                        {
                            TepihId = inventoryProduct.Id,
                            CustomerFullName = returnContext.CustomerFullName.Trim(),
                            ReturnedAt = returnCompletedAt,
                            Quantity = returnLine.Quantity,
                            RefundAmount = DecimalPrecision.Round(returnLine.PriceTotal),
                            Price = returnLine.Price,
                            Rabat = returnLine.Rabat ?? returnLine.GeneralRabat,
                            Warehouse = inventoryProduct.Warehouse,
                            ProductNumber = TextEncodingHelper.Decode(inventoryProduct.ProductNumber) ?? string.Empty,
                            ProductName = TextEncodingHelper.Decode(inventoryProduct.Name) ?? string.Empty,
                            ProductModel = TextEncodingHelper.Decode(inventoryProduct.Model) ?? string.Empty,
                            ProductColor = TextEncodingHelper.Decode(inventoryProduct.Color) ?? string.Empty,
                            PerM2 = inventoryProduct.PerM2,
                            PoMjeri = inventoryProduct.PoMjeri,
                            Width = returnLine.Width,
                            Length = returnLine.Length,
                            ConsumedLength = returnLine.ConsumedLengthPerUnit
                        };
                        _context.CustomerProductRefunds.Add(refund);

                        _context.CustomerProductReturns.Add(new CustomerProductReturn
                        {
                            ReturnBatchId = returnBatchId,
                            TepihId = inventoryProduct.Id,
                            CustomerProductRefund = refund,
                            IsIndependentRefund = true,
                            CustomerFullName = returnContext.CustomerFullName.Trim(),
                            ReturnedAt = returnCompletedAt,
                            ReturnedBy = returnedBy,
                            Quantity = returnLine.Quantity,
                            ReturnedValue = DecimalPrecision.Round(returnLine.PriceTotal),
                            Price = returnLine.Price,
                            Rabat = returnLine.Rabat ?? returnLine.GeneralRabat,
                            Warehouse = inventoryProduct.Warehouse,
                            ProductNumber = TextEncodingHelper.Decode(inventoryProduct.ProductNumber) ?? string.Empty,
                            ProductName = TextEncodingHelper.Decode(inventoryProduct.Name) ?? string.Empty,
                            ProductModel = TextEncodingHelper.Decode(inventoryProduct.Model) ?? string.Empty,
                            ProductColor = TextEncodingHelper.Decode(inventoryProduct.Color) ?? string.Empty,
                            PerM2 = inventoryProduct.PerM2,
                            PoMjeri = inventoryProduct.PoMjeri,
                            Width = returnLine.Width,
                            Length = returnLine.Length,
                            ConsumedLength = returnLine.ConsumedLengthPerUnit
                        });

                        _context.AdminNotifications.Add(new AdminNotification
                        {
                            NotificationKey = $"product-return:{Guid.NewGuid():N}",
                            Type = AdminNotificationTypes.ProductReturn,
                            TepihId = inventoryProduct.Id,
                            CustomerFullName = returnContext.CustomerFullName,
                            ProductName = TextEncodingHelper.Decode(inventoryProduct.Name) ?? string.Empty,
                            ProductNumber = TextEncodingHelper.Decode(inventoryProduct.ProductNumber) ?? string.Empty,
                            Details = returnLine.Quantity.ToString(CultureInfo.InvariantCulture),
                            CreatedUtc = notificationCreatedUtc
                        });
                        continue;
                    }

                    if (!returnLine.ReturnSourceSaleId.HasValue)
                    {
                        throw new InvalidOperationException(
                            GetLocalizedText(
                                "InvalidReturnSelection",
                                "One of the selected products does not have a valid source sale."));
                    }

                    var sourceSale = await _context.Prodaje
                        .IgnoreQueryFilters()
                        .Include(sale => sale.Tepih)
                            .ThenInclude(product => product.Dzaks)
                        .Include(sale => sale.DzakAllocations)
                        .FirstOrDefaultAsync(sale =>
                            sale.Id == returnLine.ReturnSourceSaleId.Value &&
                            !sale.Disabled &&
                            !sale.IsReservation &&
                            sale.TepihId == returnLine.Id &&
                            sale.CustomerFullName.Trim().ToUpper() == customerKey);
                    if (sourceSale?.Tepih == null || sourceSale.Quantity < returnLine.Quantity)
                    {
                        throw new InvalidOperationException(
                            GetLocalizedText(
                                "ReturnSaleChanged",
                                "The original sale changed. Refresh the return and try again."));
                    }

                    var product = sourceSale.Tepih;
                    var sourceSaleSnapshot = SerializeReturnSaleSnapshot(sourceSale, product);
                    var returnedDzakAllocations = new List<ReturnDzakAllocationSnapshot>();

                    if (!product.PoMjeri && !product.CreatedForDirectSale)
                    {
                        if (sourceSale.DzakAllocations.Count > 0)
                        {
                            returnedDzakAllocations = RestoreReturnedDzakAllocations(
                                product,
                                sourceSale.DzakAllocations,
                                returnLine.Quantity);
                        }
                        else
                        {
                            product.Quantity += returnLine.Quantity;
                        }
                    }

                    _context.CustomerProductReturns.Add(new CustomerProductReturn
                    {
                        ReturnBatchId = returnBatchId,
                        TepihId = product.Id,
                        SourceSaleId = sourceSale.Id,
                        SourceSaleTime = sourceSale.VrijemeProdaje,
                        IsIndependentRefund = false,
                        CustomerFullName = returnContext.CustomerFullName.Trim(),
                        ReturnedAt = returnCompletedAt,
                        ReturnedBy = returnedBy,
                        Quantity = returnLine.Quantity,
                        ReturnedValue = DecimalPrecision.Round(returnLine.PriceTotal),
                        Price = returnLine.Price,
                        Rabat = returnLine.Rabat ?? returnLine.GeneralRabat,
                        Warehouse = product.Warehouse,
                        ProductNumber = TextEncodingHelper.Decode(product.ProductNumber) ?? string.Empty,
                        ProductName = TextEncodingHelper.Decode(product.Name) ?? string.Empty,
                        ProductModel = TextEncodingHelper.Decode(product.Model) ?? string.Empty,
                        ProductColor = TextEncodingHelper.Decode(product.Color) ?? string.Empty,
                        PerM2 = product.PerM2,
                        PoMjeri = product.PoMjeri,
                        Width = returnLine.Width,
                        Length = returnLine.Length,
                        ConsumedLength = returnLine.ConsumedLengthPerUnit,
                        SourceSaleSnapshotJson = sourceSaleSnapshot,
                        ReturnedDzakAllocationsJson = returnedDzakAllocations.Count == 0
                            ? null
                            : JsonConvert.SerializeObject(returnedDzakAllocations)
                    });

                    sourceSale.Quantity -= returnLine.Quantity;
                    if (sourceSale.Quantity == 0)
                    {
                        _context.Prodaje.Remove(sourceSale);
                    }

                    if (product.CreatedForDirectSale)
                    {
                        directSaleProductIds.Add(product.Id);
                    }

                    if (returnedGroups.TryGetValue(sourceSale.VrijemeProdaje, out var existingGroup))
                    {
                        returnedGroups[sourceSale.VrijemeProdaje] = (
                            existingGroup.SaleId,
                            existingGroup.ProductName,
                            existingGroup.ProductNumber,
                            existingGroup.Quantity + returnLine.Quantity);
                    }
                    else
                    {
                        returnedGroups[sourceSale.VrijemeProdaje] = (
                            sourceSale.Id,
                            TextEncodingHelper.Decode(product.Name) ?? string.Empty,
                            TextEncodingHelper.Decode(product.ProductNumber) ?? string.Empty,
                            returnLine.Quantity);
                    }
                }

                foreach (var returnedGroup in returnedGroups)
                {
                    _context.AdminNotifications.Add(new AdminNotification
                    {
                        NotificationKey = $"product-return:{Guid.NewGuid():N}",
                        Type = AdminNotificationTypes.ProductReturn,
                        ProdajaId = returnedGroup.Value.SaleId,
                        CustomerFullName = returnContext.CustomerFullName,
                        SaleTime = returnedGroup.Key,
                        ProductName = returnedGroup.Value.ProductName,
                        ProductNumber = returnedGroup.Value.ProductNumber,
                        Details = returnedGroup.Value.Quantity.ToString(CultureInfo.InvariantCulture),
                        CreatedUtc = notificationCreatedUtc
                    });
                }

                await _context.SaveChangesAsync();

                if (directSaleProductIds.Count > 0)
                {
                    await DeleteDirectSaleProductsIfUnusedAsync(directSaleProductIds);
                }

                ProductReturnSession.Clear(HttpContext.Session);
                TempData["ReturnSuccess"] = string.Format(
                    CultureInfo.CurrentCulture,
                    GetLocalizedText(
                        "ProductsReturnedSuccessfully",
                        "Return completed successfully. Returned products: {0}."),
                    returnContext.Products.Sum(product => product.Quantity));
                return RedirectToAction(nameof(ReturnOfProducts));
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "Unable to complete product return for customer {Customer}.", returnContext.CustomerFullName);
                TempData["ReturnError"] = ex.Message;
                return RedirectToAction(nameof(ReturnOfProducts), new { resume = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to complete product return for customer {Customer}.", returnContext.CustomerFullName);
                TempData["ReturnError"] = GetLocalizedText(
                    "UnableToCompleteReturn",
                    "Unable to complete the return. Please try again.");
                return RedirectToAction(nameof(ReturnOfProducts), new { resume = true });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> UndoProductReturn(int id)
        {
            var returnRecord = await _context.CustomerProductReturns
                .Include(item => item.CustomerProductRefund)
                .FirstOrDefaultAsync(item => item.Id == id);
            if (returnRecord == null)
            {
                return NotFound();
            }

            if (returnRecord.IsUndone)
            {
                TempData["ReturnError"] = GetLocalizedText(
                    "ReturnAlreadyUndone",
                    "This return has already been undone.");
                return RedirectToAction("ReturnDetails", "Sales", new { id });
            }

            try
            {
                await UndoProductReturnAsync(returnRecord);
                await _context.SaveChangesAsync();

                TempData["ReturnSuccess"] = GetLocalizedText(
                    "ReturnUndone",
                    "The return was undone successfully.");
            }
            catch (InvalidOperationException ex)
            {
                TempData["ReturnError"] = ex.Message;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to undo product return {ReturnId}.", id);
                TempData["ReturnError"] = GetLocalizedText(
                    "UnableToUndoReturn",
                    "Unable to undo the return. Please try again.");
            }

            return RedirectToAction("ReturnDetails", "Sales", new { id });
        }

        private async Task UndoProductReturnAsync(CustomerProductReturn returnRecord)
        {
            var product = returnRecord.TepihId.HasValue
                ? await _context.Tepisi
                    .IgnoreQueryFilters()
                    .Include(item => item.Dzaks)
                    .FirstOrDefaultAsync(item => item.Id == returnRecord.TepihId.Value)
                : null;

            if (returnRecord.IsIndependentRefund)
            {
                if (returnRecord.CustomerProductRefund == null || product == null)
                {
                    throw new InvalidOperationException(GetLocalizedText(
                        "ReturnCannotBeUndone",
                        "This older return cannot be undone automatically because its original stock adjustment is not available."));
                }

                if (!product.PoMjeri)
                {
                    if (product.Quantity < returnRecord.Quantity)
                    {
                        throw new InvalidOperationException(GetLocalizedText(
                            "ReturnCannotBeUndone",
                            "This return cannot be undone because some of the restored quantity has already been used."));
                    }

                    product.Quantity -= returnRecord.Quantity;
                }

                _context.CustomerProductRefunds.Remove(returnRecord.CustomerProductRefund);
                returnRecord.CustomerProductRefund = null;
                returnRecord.CustomerProductRefundId = null;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(returnRecord.SourceSaleSnapshotJson))
                {
                    throw new InvalidOperationException(GetLocalizedText(
                        "ReturnCannotBeUndone",
                        "This older return cannot be undone automatically because its source-sale snapshot is not available."));
                }

                var snapshot = JsonConvert.DeserializeObject<ReturnSaleSnapshot>(returnRecord.SourceSaleSnapshotJson);
                if (snapshot == null)
                {
                    throw new InvalidOperationException(GetLocalizedText(
                        "ReturnCannotBeUndone",
                        "This return cannot be undone because its source-sale snapshot is invalid."));
                }

                if (product == null && snapshot.Product?.CreatedForDirectSale == true)
                {
                    product = RecreateDirectSaleProduct(snapshot.Product, snapshot.Quantity);
                    _context.Tepisi.Add(product);
                }

                if (product == null)
                {
                    throw new InvalidOperationException(GetLocalizedText(
                        "ReturnCannotBeUndone",
                        "This return cannot be undone because its original product is no longer available."));
                }

                var sourceSale = returnRecord.SourceSaleId.HasValue
                    ? await _context.Prodaje
                        .IgnoreQueryFilters()
                        .Include(item => item.DzakAllocations)
                        .FirstOrDefaultAsync(item => item.Id == returnRecord.SourceSaleId.Value)
                    : null;

                var recreatedSourceSale = sourceSale == null;
                if (recreatedSourceSale)
                {
                    sourceSale = new Prodaja
                    {
                        Tepih = product,
                        Quantity = snapshot.Quantity,
                        CustomerFullName = snapshot.CustomerFullName,
                        VrijemeProdaje = snapshot.SaleTime,
                        Price = snapshot.Price,
                        DirectSaleOriginalTotal = snapshot.DirectSaleOriginalTotal,
                        Rabat = snapshot.Rabat,
                        CustomWidth = snapshot.CustomWidth,
                        CustomLength = snapshot.CustomLength,
                        ConsumedLength = snapshot.ConsumedLength,
                        PlannedPaymentType = snapshot.PlannedPaymentType,
                        Prodavac = snapshot.Seller,
                        DailySalesCompletionId = snapshot.DailySalesCompletionId,
                        IsDiaryAlertEligible = snapshot.IsDiaryAlertEligible
                    };
                    _context.Prodaje.Add(sourceSale);
                }

                if (!product.PoMjeri && !product.CreatedForDirectSale)
                {
                    var returnedDzakAllocations = string.IsNullOrWhiteSpace(returnRecord.ReturnedDzakAllocationsJson)
                        ? new List<ReturnDzakAllocationSnapshot>()
                        : JsonConvert.DeserializeObject<List<ReturnDzakAllocationSnapshot>>(
                            returnRecord.ReturnedDzakAllocationsJson) ?? new List<ReturnDzakAllocationSnapshot>();

                    if (returnedDzakAllocations.Count > 0)
                    {
                        ConsumeReturnedDzakAllocations(
                            product,
                            sourceSale!.DzakAllocations,
                            returnedDzakAllocations);
                    }
                    else
                    {
                        if (product.Quantity < returnRecord.Quantity)
                        {
                            throw new InvalidOperationException(GetLocalizedText(
                                "ReturnCannotBeUndone",
                                "This return cannot be undone because some of the restored quantity has already been used."));
                        }

                        product.Quantity -= returnRecord.Quantity;
                    }
                }

                if (!recreatedSourceSale)
                {
                    sourceSale!.Quantity += returnRecord.Quantity;
                }
            }

            returnRecord.IsUndone = true;
            returnRecord.UndoneAt = DateTime.Now;
            returnRecord.UndoneBy = User.Identity?.Name?.Trim();
        }

        private static Tepih RecreateDirectSaleProduct(ReturnProductSnapshot snapshot, int quantity) =>
            new()
            {
                Name = snapshot.Name,
                ProductNumber = snapshot.ProductNumber,
                Model = snapshot.Model,
                BroaderCategory = snapshot.BroaderCategory,
                NarrowerCategory = snapshot.NarrowerCategory,
                Shape = snapshot.Shape,
                Warehouse = snapshot.Warehouse,
                DateTime = snapshot.DateTime,
                Color = snapshot.Color,
                Price = snapshot.Price,
                GeneralRabat = snapshot.GeneralRabat,
                PerM2 = snapshot.PerM2,
                PoMjeri = snapshot.PoMjeri,
                CreatedForDirectSale = true,
                IsLaterProduct = snapshot.IsLaterProduct,
                Description = snapshot.Description,
                Width = snapshot.Width,
                Length = snapshot.Length,
                Quantity = quantity
            };

        private void ConsumeReturnedDzakAllocations(
            Tepih product,
            ICollection<ProdajaDzakAllocation> sourceAllocations,
            IReadOnlyCollection<ReturnDzakAllocationSnapshot> returnedAllocations)
        {
            foreach (var allocationGroup in returnedAllocations
                         .Where(item => item.Amount > 0 && item.SackCapacity > 0)
                         .GroupBy(item => new
                         {
                             Warehouse = Tepih.TryNormalizeWarehouse(item.Warehouse, out var warehouse)
                                 ? warehouse
                                 : item.Warehouse?.Trim(),
                             item.SackCapacity
                         }))
            {
                var matchingDzaks = product.Dzaks
                    .Where(dzak =>
                        dzak.Sacks > 0 &&
                        dzak.Quantity > 0 &&
                        (dzak.SackCapacity > 0 ? dzak.SackCapacity : dzak.Quantity) == allocationGroup.Key.SackCapacity &&
                        string.Equals(
                            Tepih.TryNormalizeWarehouse(dzak.Warehouse, out var warehouse)
                                ? warehouse
                                : dzak.Warehouse?.Trim(),
                            allocationGroup.Key.Warehouse,
                            StringComparison.Ordinal))
                    .ToList();
                var quantityToConsume = allocationGroup.Sum(item => item.Amount);
                var availableQuantity = DzakHelper.CalculateUnits(matchingDzaks);
                if (availableQuantity < quantityToConsume)
                {
                    throw new InvalidOperationException(GetLocalizedText(
                        "ReturnCannotBeUndone",
                        "This return cannot be undone because some of the restored quantity has already been used."));
                }

                foreach (var dzak in matchingDzaks)
                {
                    product.Dzaks.Remove(dzak);
                    _context.Dzaks.Remove(dzak);
                }

                foreach (var remainingPart in DzakHelper.BuildRemainingParts(
                             allocationGroup.Key.SackCapacity,
                             availableQuantity - quantityToConsume))
                {
                    product.Dzaks.Add(new Dzak
                    {
                        TepihId = product.Id,
                        Sacks = remainingPart.Sacks,
                        Quantity = remainingPart.Quantity,
                        SackCapacity = allocationGroup.Key.SackCapacity,
                        Warehouse = allocationGroup.Key.Warehouse
                    });
                }
            }

            foreach (var allocation in returnedAllocations.Where(item => item.Amount > 0))
            {
                sourceAllocations.Add(new ProdajaDzakAllocation
                {
                    SourceDzakId = allocation.SourceDzakId,
                    Amount = allocation.Amount,
                    SackCapacity = allocation.SackCapacity,
                    Warehouse = allocation.Warehouse
                });
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> GetProductPickerFilterOptions(bool returnMode = false)
        {
            var canSearchByProductNumber = User.IsInRole("admin") || User.IsInRole("superadmin");
            var productsQuery = _context.Tepisi
                .AsNoTracking()
                .Where(product => !product.Disabled && !product.CreatedForDirectSale);

            if (returnMode)
            {
                var returnContext = ProductReturnSession.Get(HttpContext.Session);
                if (returnContext == null || string.IsNullOrWhiteSpace(returnContext.CustomerFullName))
                {
                    return Json(new List<object>());
                }

                // A customer may return an item without linking it to a historical sale.
                // Keep every active inventory product available in this picker.
            }

            var rowsQuery = productsQuery
                .Select(product => new
                {
                    product.ProductNumber,
                    product.Name,
                    product.Model,
                    product.Color,
                    product.Width,
                    product.Length,
                    AvailableQuantity = product.Quantity +
                        (product.Dzaks
                            .Where(dzak => dzak.Sacks > 0 && dzak.Quantity > 0)
                            .Select(dzak => (int?)(dzak.Sacks * dzak.Quantity))
                            .Sum() ?? 0) - product.ReservedQuantity
                });
            if (!returnMode)
            {
                rowsQuery = rowsQuery.Where(product => product.AvailableQuantity > 0);
            }

            var rows = await rowsQuery.ToListAsync();

            var options = rows
                .Select(row => new ProductPickerFilterOptionRowViewModel
                {
                    ProductNumber = canSearchByProductNumber
                        ? TextEncodingHelper.Decode(row.ProductNumber)?.Trim() ?? string.Empty
                        : string.Empty,
                    Name = TextEncodingHelper.Decode(row.Name)?.Trim() ?? string.Empty,
                    Model = TextEncodingHelper.Decode(row.Model)?.Trim() ?? string.Empty,
                    Color = TextEncodingHelper.Decode(row.Color)?.Trim() ?? string.Empty,
                    Size = row.Width.HasValue && row.Length.HasValue
                        ? $"{row.Width}X{row.Length}"
                        : string.Empty
                })
                .Where(row =>
                    !string.IsNullOrWhiteSpace(row.ProductNumber) ||
                    !string.IsNullOrWhiteSpace(row.Name) ||
                    !string.IsNullOrWhiteSpace(row.Model) ||
                    !string.IsNullOrWhiteSpace(row.Color) ||
                    !string.IsNullOrWhiteSpace(row.Size))
                .GroupBy(row => new
                {
                    ProductNumber = NormalizeFilterOptionKey(row.ProductNumber),
                    Name = NormalizeFilterOptionKey(row.Name),
                    Model = NormalizeFilterOptionKey(row.Model),
                    Color = NormalizeFilterOptionKey(row.Color),
                    Size = NormalizeFilterOptionKey(row.Size)
                })
                .Select(group => group.First())
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Model, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Color, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Size, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            return Json(options);
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> QRCodeScanning2()
        {
            return View("QRCodeScanning");
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult SimilarProducts()
        {
            return View();
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> SimilarProductsLookup(string data)
        {
            try
            {
                var model = await BuildSimilarProductsLookupResultAsync(data);
                model.CanViewPrice = await CanViewSimilarProductPriceAsync();
                return PartialView("_SimilarProductsLookupResult", model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Loading similar products failed for QR data {QrData}.", data);
                Response.StatusCode = StatusCodes.Status500InternalServerError;
                return PartialView("_SimilarProductsLookupResult", new SimilarProductsLookupResultViewModel
                {
                    ErrorMessage = @Inventar.Resources.Resource.ErrorLoadingSimilarProducts
                });
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> SimilarProductsLookupById(int id)
        {
            try
            {
                var matchedProduct = await _context.Tepisi
                    .AsNoTracking()
                    .FirstOrDefaultAsync(product => product.Id == id && !product.Disabled && !product.CreatedForDirectSale);

                if (matchedProduct == null)
                {
                    return PartialView("_SimilarProductsLookupResult", new SimilarProductsLookupResultViewModel
                    {
                        ErrorMessage = @Inventar.Resources.Resource.ProductSearchFailed
                    });
                }

                var model = await BuildSimilarProductsLookupResultAsync(matchedProduct);
                model.CanViewPrice = await CanViewSimilarProductPriceAsync();
                return PartialView("_SimilarProductsLookupResult", model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Loading similar products failed for product id {ProductId}.", id);
                Response.StatusCode = StatusCodes.Status500InternalServerError;
                return PartialView("_SimilarProductsLookupResult", new SimilarProductsLookupResultViewModel
                {
                    ErrorMessage = @Inventar.Resources.Resource.ErrorLoadingSimilarProducts
                });
            }
        }

        private async Task AddOrIncrementRegularScannedProductAsync(List<ScannedProductViewModel> scannedProducts, Tepih item)
        {
            var existingLine = scannedProducts.FirstOrDefault(product =>
                !product.ExistingSaleId.HasValue &&
                !product.PoMjeri &&
                !product.IsDzakSale &&
                product.Id == item.Id);
            if (existingLine != null)
            {
                existingLine.Quantity += 1;
                RecalculateScannedProductTotals(existingLine);
                MoveScannedProductToFront(scannedProducts, existingLine);
                return;
            }

            var scannedProduct = await BuildRegularScannedProductAsync(item);
            ApplyExistingSaleGroupDiscount(scannedProducts, scannedProduct);
            InsertScannedProductAtFront(scannedProducts, scannedProduct);
        }

        private async Task AddOrSetBulkScannedProductAsync(
            List<ScannedProductViewModel> scannedProducts,
            Tepih item,
            int availableQuantity)
        {
            var existingLine = scannedProducts.FirstOrDefault(product =>
                !product.ExistingSaleId.HasValue &&
                !product.PoMjeri &&
                !product.IsDzakSale &&
                product.Id == item.Id);

            if (existingLine != null)
            {
                existingLine.Quantity = availableQuantity;
                existingLine.MaxAvailableQuantity = availableQuantity;
                RecalculateScannedProductTotals(existingLine);
                MoveScannedProductToFront(scannedProducts, existingLine);
                return;
            }

            var scannedProduct = await BuildRegularScannedProductAsync(item);
            scannedProduct.Quantity = availableQuantity;
            scannedProduct.MaxAvailableQuantity = availableQuantity;
            ApplyExistingSaleGroupDiscount(scannedProducts, scannedProduct);
            RecalculateScannedProductTotals(scannedProduct);
            InsertScannedProductAtFront(scannedProducts, scannedProduct);
        }

        private static bool TrySubtractScannedProduct(
            List<ScannedProductViewModel> scannedProducts,
            Tepih item,
            out string? highlightedLineId)
        {
            highlightedLineId = null;

            // Dzak and temporary products have dedicated stock rules. Existing ordinary sale
            // lines are included so an Add Sale session can correct a previously sold quantity.
            var existingLine = scannedProducts
                .Where(product =>
                    product.Id == item.Id &&
                    !product.IsDzakSale &&
                    !product.IsDirectSaleProduct)
                .OrderByDescending(product => product.ActivityOrder)
                .FirstOrDefault();

            if (existingLine == null)
            {
                return false;
            }

            if (existingLine.ExistingSaleId.HasValue)
            {
                if (existingLine.Quantity <= 0)
                {
                    return false;
                }

                // Retain the line at zero so the existing sale can be removed safely when the
                // user confirms the updated grouped sale.
                existingLine.Quantity -= 1;
                RecalculateScannedProductTotals(existingLine);
                MoveScannedProductToFront(scannedProducts, existingLine);
                highlightedLineId = existingLine.LineId;
                return true;
            }

            if (existingLine.Quantity <= 1)
            {
                scannedProducts.Remove(existingLine);
                return true;
            }

            existingLine.Quantity -= 1;
            RecalculateScannedProductTotals(existingLine);
            MoveScannedProductToFront(scannedProducts, existingLine);
            highlightedLineId = existingLine.LineId;
            return true;
        }

        private void ApplyExistingSaleGroupDiscount(
            IEnumerable<ScannedProductViewModel> scannedProducts,
            ScannedProductViewModel scannedProduct)
        {
            if (SaleEditSession.Get(HttpContext.Session) == null)
            {
                return;
            }

            if (scannedProduct.IsLaterProduct)
            {
                return;
            }

            var matchingDiscounts = scannedProducts
                .Where(existingProduct =>
                    existingProduct.ExistingSaleId.HasValue &&
                    existingProduct.Price == scannedProduct.Price &&
                    existingProduct.PerM2 == scannedProduct.PerM2 &&
                    existingProduct.PoMjeri == scannedProduct.PoMjeri &&
                    existingProduct.Width == scannedProduct.Width &&
                    existingProduct.Length == scannedProduct.Length &&
                    string.Equals(existingProduct.Name, scannedProduct.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existingProduct.ProductNumber, scannedProduct.ProductNumber, StringComparison.OrdinalIgnoreCase))
                .Select(existingProduct => existingProduct.Rabat)
                .Where(rabat => rabat.HasValue)
                .Select(rabat => rabat!.Value)
                .ToList();

            if (matchingDiscounts.Count == 0)
            {
                return;
            }

            scannedProduct.Rabat = matchingDiscounts.Max();
            RecalculateScannedProductTotals(scannedProduct);

            if (scannedProduct.IsDirectSaleProduct)
            {
                scannedProduct.DirectSaleOriginalTotal = scannedProduct.PriceTotal;
            }
        }

        private async Task ApplyCustomerProductRabatsAsync(
            IEnumerable<ScannedProductViewModel> scannedProducts,
            string customerFullName,
            bool replaceCurrentRabats = false)
        {
            var products = scannedProducts.ToList();
            if (replaceCurrentRabats)
            {
                foreach (var scannedProduct in products.Where(product =>
                             !product.ExistingSaleId.HasValue && !product.IsLaterProduct))
                {
                    scannedProduct.Rabat = null;
                    RecalculateScannedProductTotals(scannedProduct);

                    if (scannedProduct.IsDirectSaleProduct)
                    {
                        scannedProduct.DirectSaleOriginalTotal = scannedProduct.PriceTotal;
                    }
                }
            }

            var productsWithoutManualRabat = products
                .Where(product =>
                    !product.ExistingSaleId.HasValue &&
                    !product.IsLaterProduct &&
                    !product.Rabat.HasValue &&
                    !string.IsNullOrWhiteSpace(product.ProductNumber) &&
                    !string.IsNullOrWhiteSpace(product.Name))
                .ToList();

            if (productsWithoutManualRabat.Count == 0)
            {
                return;
            }

            var normalizedCustomerFullName = customerFullName?.Trim();
            if (string.IsNullOrWhiteSpace(normalizedCustomerFullName))
            {
                foreach (var scannedProduct in productsWithoutManualRabat)
                {
                    scannedProduct.Rabat = scannedProduct.GeneralRabat;
                    RecalculateScannedProductTotals(scannedProduct);

                    if (scannedProduct.IsDirectSaleProduct)
                    {
                        scannedProduct.DirectSaleOriginalTotal = scannedProduct.PriceTotal;
                    }
                }

                return;
            }

            var customerNameKey = normalizedCustomerFullName.ToUpperInvariant();
            var customerRabats = await _context.CustomerProductRabats
                .AsNoTracking()
                .Where(rabat => rabat.CustomerFullName.Trim().ToUpper() == customerNameKey)
                .ToListAsync();
            var sizeSpecificRabats = customerRabats
                .Where(rabat => rabat.ProductSize != null)
                .GroupBy(rabat => (
                    rabat.ProductNumber.Trim().ToUpperInvariant(),
                    rabat.ProductName.Trim().ToUpperInvariant(),
                    rabat.ProductSize!.Trim().ToUpperInvariant()))
                .ToDictionary(group => group.Key, group => group.First().Rabat);
            var fallbackRabats = customerRabats
                .Where(rabat => rabat.ProductSize == null)
                .GroupBy(rabat => (
                    rabat.ProductNumber.Trim().ToUpperInvariant(),
                    rabat.ProductName.Trim().ToUpperInvariant()))
                .ToDictionary(group => group.Key, group => group.First().Rabat);

            foreach (var scannedProduct in productsWithoutManualRabat)
            {
                var productGroupKey = (
                    scannedProduct.ProductNumber.Trim().ToUpperInvariant(),
                    scannedProduct.Name.Trim().ToUpperInvariant());
                var productSize = ProductPriceGroupHelper.GetSizeKey(
                    scannedProduct.PerM2,
                    scannedProduct.PoMjeri,
                    scannedProduct.Width,
                    scannedProduct.Length);
                var rabat = scannedProduct.GeneralRabat;
                if (productSize != null &&
                    sizeSpecificRabats.TryGetValue(
                        (productGroupKey.Item1, productGroupKey.Item2, productSize),
                        out var sizeSpecificRabat))
                {
                    rabat = sizeSpecificRabat;
                }
                else if (fallbackRabats.TryGetValue(productGroupKey, out var fallbackRabat))
                {
                    rabat = fallbackRabat;
                }

                scannedProduct.Rabat = rabat;
                RecalculateScannedProductTotals(scannedProduct);

                if (scannedProduct.IsDirectSaleProduct)
                {
                    scannedProduct.DirectSaleOriginalTotal = scannedProduct.PriceTotal;
                }
            }
        }

        private async Task<SimilarProductsLookupResultViewModel> BuildSimilarProductsLookupResultAsync(string data)
        {
            if (string.IsNullOrWhiteSpace(data))
            {
                return new SimilarProductsLookupResultViewModel
                {
                    ErrorMessage = @Inventar.Resources.Resource.NoQRData
                };
            }

            var extractData = data.Split("/");
            var matchedProduct = await FindProductByQrDataAsync(extractData);
            if (matchedProduct == null)
            {
                _logger.LogWarning("SimilarProductsLookup: Couldn't find a product with properties matching QR code data: {QrData}", data);
                return new SimilarProductsLookupResultViewModel
                {
                    ErrorMessage = @Inventar.Resources.Resource.ProductNotFound
                };
            }

            return await BuildSimilarProductsLookupResultAsync(matchedProduct);
        }

        private async Task<SimilarProductsLookupResultViewModel> BuildSimilarProductsLookupResultAsync(Tepih matchedProduct)
        {
            var relatedProducts = await _context.Tepisi
                .Include(product => product.Dzaks)
                .AsNoTracking()
                .Where(product =>
                    !product.Disabled &&
                    !product.CreatedForDirectSale &&
                    product.Name == matchedProduct.Name &&
                    product.Model == matchedProduct.Model)
                .OrderBy(product => product.Color)
                .ThenBy(product => product.ProductNumber)
                .ThenBy(product => product.Width)
                .ThenBy(product => product.Length)
                .ThenBy(product => product.Id)
                .ToListAsync();

            if (relatedProducts.Count == 0)
            {
                return new SimilarProductsLookupResultViewModel
                {
                    ErrorMessage = @Inventar.Resources.Resource.NoSimilarProductFound
                };
            }

            TextEncodingHelper.DecodeProductsForDisplay(relatedProducts);

            var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(
                relatedProducts.Where(product => product.PoMjeri).Select(product => product.Id));

            var selectedProduct = relatedProducts.FirstOrDefault(product => product.Id == matchedProduct.Id) ?? relatedProducts[0];

            var groupedRows = relatedProducts
                .Select(product =>
                {
                    var displayLength = ResolveDisplayLength(product, remainingLengths);
                    var size = product.PoMjeri
                        ? PoMjeriHelper.FormatRemainingSize(product.Width, displayLength ?? 0)
                        : PoMjeriHelper.FormatSize(product.Width, product.Length);
                    var m2 = CalculateInventoryDisplayM2(product.Width, displayLength);
                    var effectiveQuantity = DzakHelper.CalculateEffectiveQuantity(product.Quantity, product.Dzaks);

                    return new
                    {
                        ProductNumber = string.IsNullOrWhiteSpace(product.ProductNumber) ? "-" : product.ProductNumber,
                        Price = DecimalPrecision.Round(product.Price),
                        Color = string.IsNullOrWhiteSpace(product.Color) ? "-" : product.Color,
                        Size = string.IsNullOrWhiteSpace(size) ? "-" : size,
                        M2 = m2,
                        Quantity = effectiveQuantity,
                        M2Total = m2.HasValue
                            ? DecimalPrecision.Round(m2.Value * effectiveQuantity)
                            : (decimal?)null,
                        SortWidth = product.Width ?? 0,
                        SortLength = displayLength ?? 0
                    };
                })
                .OrderBy(row => row.Color, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.SortWidth)
                .ThenBy(row => row.SortLength)
                .ToList();

            var rows = new List<SimilarProductsDisplayRowViewModel>();

            foreach (var colorGroup in groupedRows.GroupBy(row => row.Color, StringComparer.CurrentCultureIgnoreCase))
            {
                var groupRows = colorGroup.ToList();

                for (var index = 0; index < groupRows.Count; index++)
                {
                    var row = groupRows[index];
                    rows.Add(new SimilarProductsDisplayRowViewModel
                    {
                        ProductNumber = row.ProductNumber,
                        Price = row.Price,
                        Color = row.Color,
                        ShowColor = index == 0,
                        ColorRowSpan = index == 0 ? groupRows.Count : 0,
                        Size = row.Size,
                        M2 = row.M2,
                        Quantity = row.Quantity,
                        M2Total = row.M2Total,
                        IsGroupStart = index == 0
                    });
                }
            }

            var selectedDisplayLength = ResolveDisplayLength(selectedProduct, remainingLengths);
            var selectedSize = selectedProduct.PoMjeri
                ? PoMjeriHelper.FormatRemainingSize(selectedProduct.Width, selectedDisplayLength ?? 0)
                : PoMjeriHelper.FormatSize(selectedProduct.Width, selectedProduct.Length);
            var selectedM2 = CalculateInventoryDisplayM2(selectedProduct.Width, selectedDisplayLength);
            var selectedEffectiveQuantity = DzakHelper.CalculateEffectiveQuantity(selectedProduct.Quantity, selectedProduct.Dzaks);

            return new SimilarProductsLookupResultViewModel
            {
                Summary = new SimilarProductSummaryViewModel
                {
                    ProductNumber = string.IsNullOrWhiteSpace(selectedProduct.ProductNumber) ? "-" : selectedProduct.ProductNumber,
                    ProductName = string.IsNullOrWhiteSpace(selectedProduct.Name) ? "-" : selectedProduct.Name,
                    DiscountedPrice = CalculateDiscountedPrice(selectedProduct.Price, selectedProduct.GeneralRabat),
                    Model = string.IsNullOrWhiteSpace(selectedProduct.Model) ? "-" : selectedProduct.Model,
                    Color = string.IsNullOrWhiteSpace(selectedProduct.Color) ? "-" : selectedProduct.Color,
                    Size = string.IsNullOrWhiteSpace(selectedSize) ? "-" : selectedSize,
                    M2 = selectedM2,
                    Quantity = selectedEffectiveQuantity,
                    M2Total = selectedM2.HasValue
                        ? DecimalPrecision.Round(selectedM2.Value * selectedEffectiveQuantity)
                        : null
                },
                Rows = rows
            };
        }

        private static int? ResolveDisplayLength(Tepih product, IReadOnlyDictionary<int, int> remainingLengths)
        {
            return PoMjeriHelper.GetInventoryDisplayLength(product, remainingLengths);
        }

        private static decimal? CalculateInventoryDisplayM2(int? width, int? length)
        {
            return PoMjeriHelper.CalculateM2PerUnit(true, width, length);
        }

        private async Task<object> BuildPoMjeriPromptResponseAsync(Tepih product)
        {
            var remainingLength = await GetRemainingPoMjeriLengthAsync(product);
            var availableRemainingLength = await GetSessionAwareRemainingLengthAsync(product);

            return new
            {
                success = true,
                requiresCustomSize = true,
                productId = product.Id,
                name = TextEncodingHelper.Decode(product.Name),
                model = TextEncodingHelper.Decode(product.Model),
                productNumber = TextEncodingHelper.Decode(product.ProductNumber),
                color = TextEncodingHelper.Decode(product.Color),
                unId = TextEncodingHelper.Decode(product.UnID),
                fixedWidth = product.Width,
                originalWidth = product.Width,
                originalLength = product.Length,
                originalSize = PoMjeriHelper.FormatSize(product.Width, product.Length),
                remainingWidth = product.Width,
                remainingLength,
                availableRemainingLength,
                remainingSize = PoMjeriHelper.FormatRemainingSize(product.Width, remainingLength)
            };
        }

        private async Task<Tepih?> FindProductByQrDataAsync(string[] extractData)
        {
            return (await FindProductsByQrDataAsync(extractData)).FirstOrDefault();
        }

        private async Task<List<Tepih>> FindProductsByQrDataAsync(string[] extractData)
        {
            var products = _context.Tepisi
                .Include(product => product.Dzaks)
                .Where(product => product.Disabled != true && !product.CreatedForDirectSale);

            List<Tepih> exactMatches = [];
            if (extractData.Length == 8)
            {
                exactMatches = await products.Where(product =>
                    product.Name == extractData[0].Trim() &&
                    product.Model == extractData[1].Trim() &&
                    product.ProductNumber == extractData[2].Trim() &&
                    product.Width.ToString() == extractData[3].Trim() &&
                    product.Length.ToString() == extractData[4].Trim() &&
                    product.Color == extractData[5].Trim() &&
                    product.PerM2.ToString() == extractData[6].Trim() &&
                    product.UnID == extractData[7].Trim()).ToListAsync();
            }

            if (extractData.Length == 7)
            {
                if (string.IsNullOrEmpty(extractData[3]) && string.IsNullOrEmpty(extractData[4]))
                {
                    exactMatches = await products.Where(product =>
                        product.Name == extractData[0].Trim() &&
                        product.Model == extractData[1].Trim() &&
                        product.ProductNumber == extractData[2].Trim() &&
                        product.Color == extractData[5].Trim() &&
                        product.PerM2.ToString() == extractData[6].Trim()).ToListAsync();
                }
                else
                {
                    exactMatches = await products.Where(product =>
                        product.Name == extractData[0].Trim() &&
                        product.Model == extractData[1].Trim() &&
                        product.ProductNumber == extractData[2].Trim() &&
                        product.Width.ToString() == extractData[3].Trim() &&
                        product.Length.ToString() == extractData[4].Trim() &&
                        product.Color == extractData[5].Trim() &&
                        product.PerM2.ToString() == extractData[6].Trim()).ToListAsync();
                }
            }

            if (extractData.Length == 5)
            {
                if (string.IsNullOrEmpty(extractData[2]) && string.IsNullOrEmpty(extractData[3]))
                {
                    exactMatches = await products.Where(product =>
                        product.Name == extractData[0].Trim() &&
                        product.Model == extractData[1].Trim() &&
                        product.Color == extractData[4].Trim()).ToListAsync();
                }
                else
                {
                    exactMatches = await products.Where(product =>
                        product.Name == extractData[0].Trim() &&
                        product.Model == extractData[1].Trim() &&
                        product.Width.ToString() == extractData[2].Trim() &&
                        product.Length.ToString() == extractData[3].Trim() &&
                        product.Color == extractData[4].Trim()).ToListAsync();
                }
            }

            return exactMatches.Count > 0
                ? exactMatches
                : await FindProductsByLegacyQrTextAsync(products, extractData);
        }

        private static async Task<List<Tepih>> FindProductsByLegacyQrTextAsync(
            IQueryable<Tepih> products,
            string[] extractData)
        {
            // Existing supplier labels can contain ASCII replacements (for example C instead
            // of Č/Ć). Filter by the non-text fields in SQL, then compare the few candidates
            // with a diacritic-insensitive value in memory.
            IQueryable<Tepih> candidates;

            if (extractData.Length == 8)
            {
                candidates = products.Where(product =>
                    product.Width.ToString() == extractData[3].Trim() &&
                    product.Length.ToString() == extractData[4].Trim() &&
                    product.PerM2.ToString() == extractData[6].Trim() &&
                    product.UnID == extractData[7].Trim());

                return (await candidates.ToListAsync()).Where(product =>
                    TextEncodingHelper.QrTextEquals(product.Name, extractData[0]) &&
                    TextEncodingHelper.QrTextEquals(product.Model, extractData[1]) &&
                    TextEncodingHelper.QrTextEquals(product.ProductNumber, extractData[2]) &&
                    TextEncodingHelper.QrTextEquals(product.Color, extractData[5])).ToList();
            }

            if (extractData.Length == 7)
            {
                candidates = products.Where(product => product.PerM2.ToString() == extractData[6].Trim());
                if (!string.IsNullOrEmpty(extractData[3]) || !string.IsNullOrEmpty(extractData[4]))
                {
                    candidates = candidates.Where(product =>
                        product.Width.ToString() == extractData[3].Trim() &&
                        product.Length.ToString() == extractData[4].Trim());
                }

                return (await candidates.ToListAsync()).Where(product =>
                    TextEncodingHelper.QrTextEquals(product.Name, extractData[0]) &&
                    TextEncodingHelper.QrTextEquals(product.Model, extractData[1]) &&
                    TextEncodingHelper.QrTextEquals(product.ProductNumber, extractData[2]) &&
                    TextEncodingHelper.QrTextEquals(product.Color, extractData[5])).ToList();
            }

            if (extractData.Length == 5)
            {
                candidates = products;
                if (!string.IsNullOrEmpty(extractData[2]) || !string.IsNullOrEmpty(extractData[3]))
                {
                    candidates = candidates.Where(product =>
                        product.Width.ToString() == extractData[2].Trim() &&
                        product.Length.ToString() == extractData[3].Trim());
                }

                return (await candidates.ToListAsync()).Where(product =>
                    TextEncodingHelper.QrTextEquals(product.Name, extractData[0]) &&
                    TextEncodingHelper.QrTextEquals(product.Model, extractData[1]) &&
                    TextEncodingHelper.QrTextEquals(product.Color, extractData[4])).ToList();
            }

            return [];
        }

        private static string? GetSingleScannedProductsWarehouse(IEnumerable<ScannedProductViewModel> scannedProducts)
        {
            var warehouses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var scannedProduct in scannedProducts)
            {
                if (!Tepih.TryNormalizeWarehouse(scannedProduct.Warehouse, out var warehouse) ||
                    string.IsNullOrWhiteSpace(warehouse))
                {
                    continue;
                }

                warehouses.Add(warehouse);
                if (warehouses.Count > 1)
                {
                    return null;
                }
            }

            return warehouses.SingleOrDefault();
        }

        private static object BuildQrProductSelectionResponse(IEnumerable<Tepih> candidates)
        {
            return new
            {
                success = true,
                requiresProductSelection = true,
                candidates = candidates
                    .OrderBy(product => product.Warehouse)
                    .ThenBy(product => product.ProductNumber)
                    .ThenBy(product => product.Name)
                    .ThenBy(product => product.Model)
                    .Select(product => new
                    {
                        id = product.Id,
                        warehouse = product.Warehouse,
                        productNumber = TextEncodingHelper.Decode(product.ProductNumber),
                        name = TextEncodingHelper.Decode(product.Name),
                        model = TextEncodingHelper.Decode(product.Model),
                        color = TextEncodingHelper.Decode(product.Color),
                        size = PoMjeriHelper.FormatSize(product.Width, product.Length),
                        availableQuantity = CalculateAvailableQuantity(product, product.Dzaks)
                    })
            };
        }

        private static bool TryParseLastScanTimestamp(string? rawValue, out long timestampMs)
        {
            timestampMs = 0;

            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return false;
            }

            if (long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixTimestampMs))
            {
                timestampMs = unixTimestampMs;
                return true;
            }

            if (DateTimeOffset.TryParse(rawValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var roundtripTimestamp))
            {
                timestampMs = roundtripTimestamp.ToUnixTimeMilliseconds();
                return true;
            }

            foreach (var culture in LocalizationSettings.SupportedCultures)
            {
                if (DateTime.TryParse(rawValue, culture, DateTimeStyles.AssumeLocal, out var localizedTimestamp))
                {
                    timestampMs = new DateTimeOffset(DateTime.SpecifyKind(localizedTimestamp, DateTimeKind.Local)).ToUnixTimeMilliseconds();
                    return true;
                }
            }

            return false;
        }

        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> ProcessQRCode(string data, bool subtractionMode = false)
        {
            try
            {
                // ------------------------------
                // DUPLICATE FAST-SCAN PROTECTION
                // ------------------------------
                var lastScan = HttpContext.Session.GetString(LastScanValueSessionKey);
                var lastScanTimeString = HttpContext.Session.GetString(LastScanTimeSessionKey);
                var currentScanTimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                if (lastScan == data && TryParseLastScanTimestamp(lastScanTimeString, out var lastScanTimestampMs))
                {
                    // If scanned again within 800 milliseconds → IGNORE
                    if (currentScanTimestampMs - lastScanTimestampMs < DuplicateFastScanWindowMs)
                    {
                        return Json(new { success = false, message = Inventar.Resources.Resource.DuplicateFastScanIgnored });
                    }
                }

                // Save current scan as last scan
                HttpContext.Session.SetString(LastScanValueSessionKey, data);
                HttpContext.Session.SetString(LastScanTimeSessionKey, currentScanTimestampMs.ToString(CultureInfo.InvariantCulture));

                var extractData = data.Split("/");
                var matchingProducts = await FindProductsByQrDataAsync(extractData);
                if (matchingProducts.Count == 0)
                {
                    _logger.LogWarning("ProcessQRCode: Couldn't find a product with properties matching QR Code data: {data}", data);
                    return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
                }

                var scannedProducts = GetScannedProducts();
                var item = matchingProducts.Count == 1
                    ? matchingProducts[0]
                    : null;

                if (item == null)
                {
                    var scannedProductsWarehouse = GetSingleScannedProductsWarehouse(scannedProducts);
                    if (!string.IsNullOrWhiteSpace(scannedProductsWarehouse))
                    {
                        var warehouseMatches = matchingProducts
                            .Where(product => string.Equals(
                                product.Warehouse,
                                scannedProductsWarehouse,
                                StringComparison.OrdinalIgnoreCase))
                            .ToList();

                        if (warehouseMatches.Count == 1)
                        {
                            item = warehouseMatches[0];
                            _logger.LogInformation(
                                "ProcessQRCode: Resolved {CandidateCount} QR matches to product {ProductId} using the cart warehouse {Warehouse}.",
                                matchingProducts.Count,
                                item.Id,
                                scannedProductsWarehouse);
                        }
                    }

                    if (item == null)
                    {
                        return Json(BuildQrProductSelectionResponse(matchingProducts));
                    }
                }

                bool isPageReload = Request.Headers["Cache-Control"].ToString().Contains("max-age=0");
                if (isPageReload)
                {
                    return View("QRCodeScanning", scannedProducts);
                }

                if (subtractionMode)
                {
                    if (!TrySubtractScannedProduct(scannedProducts, item, out var highlightedLineId))
                    {
                        return Json(new
                        {
                            success = false,
                            message = GetLocalizedText(
                                "ProductNotInCartForSubtraction",
                                "The scanned product is not in the cart.")
                        });
                    }

                    HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));
                    return Json(new { success = true, highlightedLineId });
                }

                if (item.PoMjeri)
                {
                    return Json(await BuildPoMjeriPromptResponseAsync(item));
                }

                await AddOrIncrementRegularScannedProductAsync(scannedProducts, item);
                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));

                return Json(new { success = true });
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "QR code processing went wrong for QR code with data: {data}.",data);
                return StatusCode(500, Inventar.Resources.Resource.ErrorProcessingQR);
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> PrepareProductSelection(int id, bool subtractionMode = false)
        {
            try
            {
                var item = await _context.Tepisi
                    .Include(product => product.Dzaks)
                    .FirstOrDefaultAsync(product => product.Id == id && !product.Disabled && !product.CreatedForDirectSale);
                if (item == null)
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
                }

                var scannedProducts = GetScannedProducts();
                if (subtractionMode)
                {
                    if (!TrySubtractScannedProduct(scannedProducts, item, out var highlightedLineId))
                    {
                        return Json(new
                        {
                            success = false,
                            message = GetLocalizedText(
                                "ProductNotInCartForSubtraction",
                                "The selected product is not in the cart.")
                        });
                    }

                    HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));
                    return Json(new { success = true, highlightedLineId });
                }

                if (item.PoMjeri)
                {
                    return Json(await BuildPoMjeriPromptResponseAsync(item));
                }

                await AddOrIncrementRegularScannedProductAsync(scannedProducts, item);
                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));

                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PrepareProductSelection failed for product {ProductId}.", id);
                return StatusCode(500, Inventar.Resources.Resource.ErrorPreparingProduct);
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> AddProductsByParameters([FromBody] BulkProductSelectionRequestViewModel? model)
        {
            var productIds = model?.ProductIds
                .Where(id => id > 0)
                .Distinct()
                .ToList() ?? [];

            if (productIds.Count == 0)
            {
                return Json(new
                {
                    success = false,
                    message = GetLocalizedText("SelectAtLeastOneProduct", "Select at least one product.")
                });
            }

            try
            {
                var products = await _context.Tepisi
                    .Include(product => product.Dzaks)
                    .Where(product =>
                        productIds.Contains(product.Id) &&
                        !product.Disabled &&
                        !product.CreatedForDirectSale)
                    .OrderBy(product => product.Name)
                    .ThenBy(product => product.Model)
                    .ThenBy(product => product.Color)
                    .ThenBy(product => product.Id)
                    .ToListAsync();

                var scannedProducts = GetScannedProducts();
                var addedCount = 0;
                var skippedCount = productIds.Count - products.Count;

                foreach (var product in products)
                {
                    // Per-measure products need a custom cut, and sack stock needs an explicit allocation.
                    if (product.PoMjeri || product.Dzaks.Any(dzak => dzak.Sacks > 0 && dzak.Quantity > 0))
                    {
                        skippedCount++;
                        continue;
                    }

                    var availableQuantity = CalculateAvailableQuantity(product, product.Dzaks);
                    if (availableQuantity < 1)
                    {
                        skippedCount++;
                        continue;
                    }

                    await AddOrSetBulkScannedProductAsync(scannedProducts, product, availableQuantity);
                    addedCount++;
                }

                if (addedCount == 0)
                {
                    return Json(new
                    {
                        success = false,
                        message = GetLocalizedText(
                            "NoProductsAvailableToAdd",
                            "No selected products with available inventory could be added.")
                    });
                }

                HttpContext.Session.SetString(ScannedProductsSessionKey, JsonConvert.SerializeObject(scannedProducts));

                return Json(new
                {
                    success = true,
                    addedCount,
                    skippedCount,
                    message = skippedCount > 0
                        ? GetLocalizedText(
                            "BulkAddSkippedProducts",
                            "Some products were skipped because they require an individual selection or have no available quantity.")
                        : null
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Adding selected products to the QR scan cart failed.");
                return StatusCode(500, GetLocalizedText("FailedToAddProduct", "Failed to add product."));
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> PrepareDzakSelection(int id, string? lineId = null)
        {
            try
            {
                var product = await _context.Tepisi
                    .Include(item => item.Dzaks)
                    .FirstOrDefaultAsync(item => item.Id == id && !item.Disabled && !item.CreatedForDirectSale);

                if (product == null)
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
                }

                if (product.PoMjeri)
                {
                    return Json(new
                    {
                        success = false,
                        message = GetLocalizedText("SacksNotSupportedForPerMeasureProducts", "Sacks are currently not supported for per-measure products.")
                    });
                }

                var dzaks = product.Dzaks
                    .Where(item => item.Sacks > 0 && item.Quantity > 0)
                    .OrderByDescending(item => item.Quantity)
                    .ThenByDescending(item => item.Sacks)
                    .ToList();

                if (dzaks.Count == 0)
                {
                    return Json(new
                    {
                        success = false,
                        message = GetLocalizedText("NoSacksAvailableForProduct", "There are no available sacks for this product.")
                    });
                }

                var existingDzakLine = FindDzakSaleLine(GetScannedProducts(), id, lineId);
                var selectedAmountsByDzakId = existingDzakLine?.DzakAllocations?
                    .GroupBy(item => item.DzakId)
                    .ToDictionary(group => group.Key, group => group.Sum(item => item.SelectedAmount))
                    ?? new Dictionary<int, int>();

                return Json(new
                {
                    success = true,
                    productId = product.Id,
                    lineId = existingDzakLine?.LineId,
                    name = product.Name,
                    productNumber = product.ProductNumber,
                    model = product.Model,
                    baseQuantity = product.Quantity,
                    effectiveQuantity = DzakHelper.CalculateEffectiveQuantity(product.Quantity, dzaks),
                    items = dzaks.Select(item => new
                    {
                        dzakId = item.Id,
                        sacks = item.Sacks,
                        quantity = item.Quantity,
                        sackCapacity = item.SackCapacity > 0 ? item.SackCapacity : item.Quantity,
                        warehouse = item.Warehouse,
                        totalAmount = item.Sacks * item.Quantity,
                        selectedAmount = selectedAmountsByDzakId.TryGetValue(item.Id, out var selectedAmount) ? selectedAmount : 0
                    })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PrepareDzakSelection failed for product {ProductId}.", id);
                return StatusCode(500, GetLocalizedText("ErrorPreparingSacks", "An error occurred while preparing sacks."));
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> AddDzakScannedProduct([FromBody] DzakAllocationRequestViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return Json(new { success = false, message = GetLocalizedText("InvalidProductData", "Invalid product data.") });
            }

            try
            {
                var product = await _context.Tepisi
                    .Include(item => item.Dzaks)
                    .FirstOrDefaultAsync(item => item.Id == model.ProductId && !item.Disabled && !item.CreatedForDirectSale);

                if (product == null)
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
                }

                if (product.PoMjeri)
                {
                    return Json(new
                    {
                        success = false,
                        message = GetLocalizedText("SacksNotSupportedForPerMeasureProducts", "Sacks are currently not supported for per-measure products.")
                    });
                }

                var normalizedSelections = NormalizeDzakAllocationSelections(model.Items);
                if (normalizedSelections.Count == 0)
                {
                    return Json(new
                    {
                        success = false,
                        message = GetLocalizedText("NoSacksSelected", "No sack quantities were selected.")
                    });
                }

                var dzaksById = product.Dzaks
                    .Where(item => item.Sacks > 0 && item.Quantity > 0)
                    .ToDictionary(item => item.Id);

                foreach (var selection in normalizedSelections)
                {
                    if (!dzaksById.TryGetValue(selection.DzakId, out var dzak))
                    {
                        return Json(new
                        {
                            success = false,
                            message = GetLocalizedText("SelectedSackWasNotFound", "One of the selected sacks was not found.")
                        });
                    }

                    var maxAmount = DzakHelper.CalculateUnits(dzak);
                    if (selection.SelectedAmount > maxAmount)
                    {
                        return Json(new
                        {
                            success = false,
                            message = string.Format(
                                CultureInfo.CurrentCulture,
                                GetLocalizedText("SackSelectionExceedsAvailableAmount", "Selected sack amount exceeds the available amount ({0})."),
                                maxAmount)
                        });
                    }

                    selection.Sacks = dzak.Sacks;
                    selection.Quantity = dzak.Quantity;
                    selection.SackCapacity = dzak.SackCapacity > 0 ? dzak.SackCapacity : dzak.Quantity;
                    selection.Warehouse = dzak.Warehouse;
                }

                var scannedProducts = GetScannedProducts();
                var existingDzakLine = FindDzakSaleLine(scannedProducts, product.Id, model.LineId);
                var sourceRegularLine = FindRegularScannedProductLine(scannedProducts, product.Id, model.LineId);

                if (existingDzakLine == null)
                {
                    var scannedDzakProduct = await BuildDzakSaleScannedProductAsync(product, normalizedSelections);
                    ApplyExistingSaleGroupDiscount(scannedProducts, scannedDzakProduct);
                    InsertScannedProductAtFront(scannedProducts, scannedDzakProduct);
                }
                else
                {
                    existingDzakLine.DzakAllocations = normalizedSelections;
                    existingDzakLine.IsDzakSale = true;
                    existingDzakLine.HasDzakInventory = true;
                    existingDzakLine.Quantity = CalculateTotalSelectedDzakAmount(normalizedSelections);
                    RecalculateScannedProductTotals(existingDzakLine);
                    MoveScannedProductToFront(scannedProducts, existingDzakLine);
                }

                if (sourceRegularLine != null)
                {
                    scannedProducts.Remove(sourceRegularLine);
                }

                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddDzakScannedProduct failed for product {ProductId}.", model.ProductId);
                return StatusCode(500, GetLocalizedText("ErrorAddingSackSale", "An error occurred while adding the sack sale."));
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> CreateDirectSaleProduct([FromBody] CreateDirectSaleProductRequestViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return Json(new { success = false, message = Inventar.Resources.Resource.InvalidProductData });
            }

            try
            {
                var normalizedName = TextEncodingHelper.NormalizeInput(model.Name)?.Trim();
                if (string.IsNullOrWhiteSpace(normalizedName))
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.ProductNameRequired });
                }

                var normalizedProductNumber = TextEncodingHelper.NormalizeInput(model.ProductNumber)?.Trim();

                if (!TryParseDirectSaleProductType(model.ProductType, out var perM2, out var poMjeri))
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.SelectValidProductType });
                }

                var width = model.Width;
                var length = model.Length;

                if (perM2 || poMjeri)
                {
                    if (!width.HasValue || !length.HasValue)
                    {
                        return Json(new { success = false, message = Inventar.Resources.Resource.WidthAndLengthRequiredForSelectedProductType });
                    }
                }
                else if (width.HasValue != length.HasValue)
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.EnterBothWidthAndLength });
                }

                var product = new Tepih
                {
                    Name = TruncateValue(normalizedName, 50),
                    ProductNumber = model.IsLaterProduct && !string.IsNullOrWhiteSpace(normalizedProductNumber)
                        ? TruncateValue(normalizedProductNumber, 20)
                        : "DEF",
                    Model = "DEF",
                    Color = "DEF",
                    BroaderCategory = "DEF",
                    NarrowerCategory = "DEF",
                    Shape = Tepih.DefaultShapeValue,
                    Quantity = model.Quantity,
                    Price = Math.Round(model.Price, 4, MidpointRounding.AwayFromZero),
                    ReservedQuantity = 0,
                    PerM2 = perM2,
                    PoMjeri = poMjeri,
                    IsPublished = false,
                    Disabled = false,
                    CreatedForDirectSale = true,
                    IsLaterProduct = model.IsLaterProduct,
                    DateTime = null,
                    QRCodeUrl = null,
                    Length = length,
                    Width = width,
                    UnID = null,
                    Description = null,
                    Slug = null,
                    OnlinePrice = null,
                    ShortDescription = null,
                    SeoTitle = null,
                    SeoDescription = null
                };

                _context.Tepisi.Add(product);
                await _context.SaveChangesAsync();

                var scannedProducts = GetScannedProducts();
                InsertScannedProductAtFront(scannedProducts, BuildDirectSaleScannedProduct(product, model.Quantity));
                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));

                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create a direct-sale placeholder product for QR checkout.");
                return StatusCode(500, Inventar.Resources.Resource.ErrorCreatingTemporaryProduct);
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> AddPoMjeriScannedProduct([FromBody] PoMjeriSelectionRequestViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return Json(new { success = false, message = Inventar.Resources.Resource.InvalidDimensions });
            }

            try
            {
                var product = await _context.Tepisi.FirstOrDefaultAsync(item => item.Id == model.ProductId && !item.Disabled);
                if (product == null)
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.ProductNotFound });
                }

                if (!product.PoMjeri || !product.Width.HasValue || !product.Length.HasValue)
                {
                    return Json(new { success = false, message = Inventar.Resources.Resource.SelectedProductIsNotPerMeasure });
                }

                var remainingLength = await GetSessionAwareRemainingLengthAsync(product);
                var remainingWidth = product.Width.Value;
                var fixedWidth = remainingWidth;

                if (model.CustomLength > remainingLength)
                {
                    return Json(new { success = false, message = $"{Inventar.Resources.Resource.TheEnteredLengthCannotBeGreaterThanTheRemainingLength}." });
                }

                var scannedProduct = await BuildPoMjeriScannedProductAsync(product, fixedWidth, model.CustomLength);
                var scannedProducts = GetScannedProducts();
                ApplyExistingSaleGroupDiscount(scannedProducts, scannedProduct);

                var matchingLine = scannedProducts.FirstOrDefault(item =>
                    item.PoMjeri &&
                    item.Id == product.Id &&
                    item.Width == scannedProduct.Width &&
                    item.Length == scannedProduct.Length &&
                    item.ConsumedLengthPerUnit == scannedProduct.ConsumedLengthPerUnit);

                if (matchingLine != null)
                {
                    var availableLengthExcludingCurrent = await GetSessionAwareRemainingLengthAsync(product, matchingLine.LineId);
                    var maxAvailableQuantity = PoMjeriHelper.CalculateMaxAvailableQuantity(
                        product.Width ?? 0,
                        availableLengthExcludingCurrent,
                        matchingLine.Width ?? 0,
                        matchingLine.Length ?? 0);

                    if (matchingLine.Quantity >= maxAvailableQuantity)
                    {
                        return Json(new
                        {
                            success = false,
                            message = string.Format(CultureInfo.CurrentCulture, Inventar.Resources.Resource.MaxPiecesForGivenProduct, maxAvailableQuantity)
                        });
                    }

                    matchingLine.Quantity += 1;
                    matchingLine.RemainingLength = scannedProduct.RemainingLength;
                    matchingLine.MaxAvailableQuantity = maxAvailableQuantity;
                    RecalculateScannedProductTotals(matchingLine);
                    MoveScannedProductToFront(scannedProducts, matchingLine);
                }
                else
                {
                    InsertScannedProductAtFront(scannedProducts, scannedProduct);
                }

                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AddPoMjeriScannedProduct failed for product {ProductId}.", model.ProductId);
                return StatusCode(500, Inventar.Resources.Resource.ErrorAddingPerMeasureProduct);
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult Update([FromBody] ScannedProductPriceUpdateRequestViewModel model)
        {
            try
            {
                if (model.Price < 0 || model.Rabat is < 0 or > 100 ||
                    (model.Rabat.HasValue && decimal.Round(model.Rabat.Value, 2) != model.Rabat.Value))
                {
                    _logger.LogWarning("Invalid price or discount submitted for scanned product lines {LineIds}.", model.LineIds);
                    return Json(new { success = false, message = Inventar.Resources.Resource.InvalidPrice });
                }

                var lineIds = model.LineIds
                    .Where(lineId => !string.IsNullOrWhiteSpace(lineId))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (lineIds.Count == 0)
                {
                    return Json(new { success = false });
                }

                List<ScannedProductViewModel> scannedProds = GetScannedProducts();
                var matchingValues = scannedProds
                    .Where(product => lineIds.Contains(product.LineId))
                    .ToList();
                if (matchingValues.Count != lineIds.Count)
                {
                    _logger.LogError("Update price for scanned products: one or more lines were not found. Requested lines: {LineIds}", lineIds);
                    return Json(new { success = false });
                }

                foreach (var matchingValue in matchingValues)
                {
                    matchingValue.Price = model.Price;
                    matchingValue.Rabat = model.Rabat;
                    matchingValue.PriceTotal = InventoryPricingHelper.CalculateDiscountedLineTotal(
                        matchingValue.PerM2,
                        matchingValue.PoMjeri,
                        matchingValue.Price,
                        matchingValue.Width,
                        matchingValue.Length,
                        matchingValue.Quantity,
                        matchingValue.Rabat);

                    if (matchingValue.IsDirectSaleProduct)
                    {
                        matchingValue.DirectSaleOriginalTotal = matchingValue.PriceTotal;
                    }
                }

                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProds));
                PublishActiveLiveCartDisplay();

                return Json(new { success = true });
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Applying discount or changing price mannualy went wrong.");
                return StatusCode(500, Inventar.Resources.Resource.ErrorUpdatingProductPrice);
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyCustomerProductRabats([FromForm] string? customerFullName)
        {
            try
            {
                var scannedProducts = GetScannedProducts();
                await ApplyCustomerProductRabatsAsync(
                    scannedProducts,
                    customerFullName ?? string.Empty,
                    replaceCurrentRabats: true);

                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));
                PublishActiveLiveCartDisplay();

                return Json(new
                {
                    success = true,
                    lines = scannedProducts.Select(product => new
                    {
                        lineId = product.LineId,
                        rabat = product.Rabat ?? 0,
                        priceTotal = product.PriceTotal
                    })
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Applying customer rabats failed for {CustomerFullName}.", customerFullName);
                return StatusCode(500, new
                {
                    success = false,
                    message = Inventar.Resources.Resource.ErrorUpdatingProductPrice
                });
            }
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Delete(int id)
        {
            Tepih tepih = await _tepihRepository.GetByIdAsyncNoTracking(id);
            if (tepih == null)
            {
                _logger.LogError("Delete product: No product was found matching this ID: {id}", id);
                return NotFound("No product was found for deleting!");
            }
            return View(tepih);
        }

        [HttpPost, ActionName("Delete")]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> DeleteTepih(int id)
        {
            Tepih tepih = await _tepihRepository.GetByIdAsync(id);
            if (tepih == null)
            {
                _logger.LogWarning("DeleteTepih: Tepih with ID {id} not found.", id);
                return NotFound("Product not found.");
            }

            if (!string.IsNullOrWhiteSpace(tepih.QRCodeUrl))
            {
                try
                {
                    if (CloudinaryHelper.TryGetPublicIdFromUrlFromFolder(tepih.QRCodeUrl, out var publicId))
                    {
                        await _photoService.DeletePhotoAsync(publicId);
                    }
                    else if (QrCodeStorageHelper.TryMapLocalUrlToFilePath(_env.WebRootPath, tepih.QRCodeUrl, out var localFilePath) &&
                             System.IO.File.Exists(localFilePath))
                    {
                        System.IO.File.Delete(localFilePath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete QR code image for product {id} with URL: {url}", id, tepih.QRCodeUrl);
                    return StatusCode(500, "An error occurred while deleting the QR code image.");
                }
            }

            try
            {
                tepih.Disabled = true;
                var storefrontImages = await _context.ProductImages
                    .Where(image => image.TepihId == tepih.Id && !image.Disabled)
                    .ToListAsync();

                foreach (var storefrontImage in storefrontImages)
                {
                    storefrontImage.Disabled = true;
                }

                _tepihRepository.Update(tepih);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while disabling Tepih with ID {id}", id);
                return StatusCode(500, "An error occurred while deleting the product.");
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> DeleteSelectedProducts([FromBody] BulkProductSelectionRequestViewModel? request)
        {
            var productIds = (request?.ProductIds ?? [])
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            if (productIds.Count == 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = GetLocalizedText("NoProductsSelected", "Select at least one product.")
                });
            }

            try
            {
                var products = await _context.Tepisi
                    .Where(product => productIds.Contains(product.Id) && !product.Disabled)
                    .ToListAsync();

                if (products.Count == 0)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = GetLocalizedText("NoProductsSelected", "No active products were selected.")
                    });
                }

                var activeProductIds = products.Select(product => product.Id).ToList();
                var activeImages = await _context.ProductImages
                    .Where(image =>
                        activeProductIds.Contains(image.TepihId) &&
                        !image.Disabled)
                    .ToListAsync();

                foreach (var product in products)
                {
                    product.Disabled = true;
                }

                foreach (var image in activeImages)
                {
                    image.Disabled = true;
                }

                await _context.SaveChangesAsync();

                return Json(new
                {
                    success = true,
                    deletedCount = products.Count,
                    deletedProductIds = products.Select(product => product.Id).ToList(),
                    message = string.Format(
                        GetLocalizedText("ProductsDeletedSuccessfully", "Successfully deleted {0} product(s)."),
                        products.Count)
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Bulk product deletion failed for product IDs {ProductIds}.", productIds);
                return StatusCode(500, new
                {
                    success = false,
                    message = GetLocalizedText("UnableToDeleteProducts", "Unable to delete the selected products. Please try again.")
                });
            }
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Edit(int id, string? returnUrl = null)
        {
            Tepih tepih = await _context.Tepisi
                .Include(t => t.ProductImages)
                .Include(t => t.Dzaks)
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == id);
            if (tepih == null)
            {
                _logger.LogWarning("EditTepih: Tepih with ID {id} not found.", id);
                return NotFound("Product not found.");
            }
            TextEncodingHelper.DecodeProductForDisplay(tepih);
            var tepihVM = new EditTepihViewModel
            {
                Id = tepih.Id,
                ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null,
                Name = tepih.Name,
                ProductNumber = tepih.ProductNumber,
                Model = tepih.Model,
                BroaderCategory = tepih.BroaderCategory,
                NarrowerCategory = tepih.NarrowerCategory,
                Shape = tepih.Shape,
                Warehouse = tepih.Warehouse,
                DateTime = tepih.DateTime,
                Quantity = tepih.Quantity,
                QRCodeUrl = tepih.QRCodeUrl,
                Length = tepih.Length,
                Width = tepih.Width,
                Color = tepih.Color,
                Price = tepih.Price,
                OnlinePrice = tepih.OnlinePrice,
                PerM2 = tepih.PerM2,
                PoMjeri = tepih.PoMjeri,
                UnID = tepih.UnID,
                RemainingSize = tepih.PoMjeri ? PoMjeriHelper.FormatRemainingSize(tepih.Width, await GetRemainingPoMjeriLengthAsync(tepih)) : null,
                Description = tepih.Description,
                ShortDescription = tepih.ShortDescription,
                SeoTitle = tepih.SeoTitle,
                SeoDescription = tepih.SeoDescription,
                Slug = tepih.Slug,
                IsPublished = tepih.IsPublished,
                ReservedQuantity = tepih.ReservedQuantity,
                AvailableQuantity = CalculateAvailableQuantity(tepih, tepih.Dzaks),
                ProductImages = MapProductImages(tepih.ProductImages),
                Dzaks = tepih.Dzaks
                    .Where(item => item.Sacks > 0 && item.Quantity > 0)
                    .OrderByDescending(item => item.Quantity)
                    .ThenByDescending(item => item.Sacks)
                    .Select(item => new DzakInstanceListItemViewModel
                    {
                        Id = item.Id,
                        Sacks = item.Sacks,
                        Quantity = item.Quantity,
                        Warehouse = item.Warehouse
                    })
                    .ToList(),
                Disabled = tepih.Disabled
            };

            return View(tepihVM);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Edit(int id, EditTepihViewModel tepihVM)
        {
            NormalizeProductTextFields(tepihVM);
            if (string.IsNullOrWhiteSpace(tepihVM.Warehouse))
            {
                ModelState.AddModelError(
                    nameof(EditTepihViewModel.Warehouse),
                    GetLocalizedText("WarehouseRequired", "Warehouse is required."));
            }
            else if (!Tepih.TryNormalizeWarehouse(tepihVM.Warehouse, out var normalizedWarehouse))
            {
                ModelState.AddModelError(
                    nameof(EditTepihViewModel.Warehouse),
                    GetLocalizedText("InvalidWarehouse", "Warehouse must be Kašmir or Nagrada."));
            }
            else
            {
                tepihVM.Warehouse = normalizedWarehouse;
            }

            if (!ModelState.IsValid)
            {
                ModelState.AddModelError("", "Editovanje tepiha nije uspjelo");
                _logger.LogWarning("EditTepih post: ModelState is Invalid!");
                tepihVM.ProductImages = await LoadProductImagesAsync(id);
                return View("Edit", tepihVM);
            }

            var proizvod = await _tepihRepository.GetByIdAsyncNoTracking(id);

            if (proizvod == null)
            {
                return NotFound("Product not found.");
            }

            var applyWarehouseToProductGroup = tepihVM.ApplyWarehouseToProductGroup &&
                !string.Equals(proizvod.Warehouse, tepihVM.Warehouse, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(proizvod.ProductNumber) &&
                !string.IsNullOrWhiteSpace(proizvod.Name);

            var tepihEdit = new Tepih
            {
                Id = id,
                Name = tepihVM.Name,
                ProductNumber = tepihVM.ProductNumber,
                Model = tepihVM.Model,
                BroaderCategory = ProductCategoryHelper.Normalize(tepihVM.BroaderCategory),
                NarrowerCategory = ProductCategoryHelper.Normalize(tepihVM.NarrowerCategory),
                Shape = tepihVM.Shape,
                Warehouse = tepihVM.Warehouse,
                DateTime = tepihVM.DateTime,
                Quantity = tepihVM.Quantity,
                QRCodeUrl = tepihVM.QRCodeUrl,
                Length = proizvod.Length,
                Width = proizvod.Width,
                Color = tepihVM.Color,
                Price = tepihVM.Price,
                GeneralRabat = proizvod.GeneralRabat,
                OnlinePrice = proizvod.OnlinePrice ?? tepihVM.Price,
                PerM2 = proizvod.PoMjeri ? true : tepihVM.PerM2,
                PoMjeri = proizvod.PoMjeri,
                UnID = proizvod.UnID,
                Description = tepihVM.Description,
                ShortDescription = proizvod.ShortDescription,
                SeoTitle = proizvod.SeoTitle,
                SeoDescription = proizvod.SeoDescription,
                Slug = proizvod.Slug,
                IsPublished = proizvod.IsPublished,
                ReservedQuantity = proizvod.ReservedQuantity,
                RowVersion = proizvod.RowVersion,
                Disabled = proizvod.Disabled
            };

            if (proizvod.PoMjeri)
            {
                tepihEdit.Quantity = proizvod.Quantity;
            }

            try
            {
                if (applyWarehouseToProductGroup)
                {
                    var executionStrategy = _context.Database.CreateExecutionStrategy();
                    await executionStrategy.ExecuteAsync(async () =>
                    {
                        await using var transaction = await _context.Database.BeginTransactionAsync();

                        _context.Update(tepihEdit);
                        if (tepihEdit.RowVersion != null)
                        {
                            _context.Entry(tepihEdit).Property(product => product.RowVersion).OriginalValue = tepihEdit.RowVersion;
                        }

                        await _context.SaveChangesAsync();

                        var groupProducts = await _context.Tepisi
                            .Where(product =>
                                product.Id != id &&
                                product.ProductNumber == proizvod.ProductNumber &&
                                product.Name == proizvod.Name)
                            .ToListAsync();

                        foreach (var groupProduct in groupProducts)
                        {
                            groupProduct.Warehouse = tepihVM.Warehouse;
                        }

                        await _context.SaveChangesAsync();

                        await transaction.CommitAsync();
                    });
                }
                else
                {
                    _tepihRepository.Update(tepihEdit);
                }

                _businessAuditLogger.LogProductChanged(proizvod, tepihEdit);

                TempData["InventoryItemSuccessMessage"] = applyWarehouseToProductGroup
                    ? GetLocalizedText(
                        "ProductUpdatedAndWarehouseAppliedToProductGroup",
                        "Product updated successfully. The warehouse was also updated for all products with the same Product Number and Name.")
                    : GetLocalizedText(
                        "ProductUpdatedSuccessfully",
                        "Product updated successfully.");
                return Url.IsLocalUrl(tepihVM.ReturnUrl)
                    ? LocalRedirect(tepihVM.ReturnUrl)
                    : RedirectToAction("Index");
            }
            catch(Exception ex)
            {
                _logger.LogError(ex,"EditTepih post: Editing product with id {id} failed!!! ",id);
                return StatusCode(500, "An error occurred while editing the product.");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> UploadInventoryGalleryMedia(
            int id,
            List<IFormFile> files,
            string? altText,
            bool reuseForGroup,
            bool reuseForColorGroup,
            string? returnUrl)
        {
            // Gallery uploads are a separate request, so retain the originating local route.
            var safeReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null;

            var tepih = await _context.Tepisi
                .Include(t => t.ProductImages)
                .FirstOrDefaultAsync(t => t.Id == id && !t.Disabled);

            if (tepih == null)
            {
                return NotFound(AppResource.ProductNotFound);
            }

            if (reuseForGroup && reuseForColorGroup)
            {
                TempData["InventoryGalleryErrorMessage"] = AppResource.InventoryGalleryOnlyOneReuseOption;
                return RedirectToAction(nameof(Edit), new { id, returnUrl = safeReturnUrl });
            }

            if (files == null || files.Count == 0)
            {
                TempData["InventoryGalleryErrorMessage"] = AppResource.InventoryGallerySelectAtLeastOneFile;
                return RedirectToAction(nameof(Edit), new { id, returnUrl = safeReturnUrl });
            }

            var activeImages = tepih.ProductImages
                .Where(image => !image.Disabled && ProductMediaFolders.IsInventoryGalleryMedia(image.CloudinaryPublicId))
                .ToList();
            var hasPrimary = activeImages.Any(image => image.IsPrimary && !IsVideoMediaType(image.MediaType));
            var nextSortOrder = activeImages.Any() ? activeImages.Max(image => image.SortOrder) + 1 : 1;
            var successfulUploads = 0;
            var uploadedImageSeeds = new List<ProductImageSeed>();

            foreach (var file in files.Where(file => file.Length > 0))
            {
                var mediaType = file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                    ? "video"
                    : "image";

                if (!file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
                    !file.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                {
                    TempData["InventoryGalleryErrorMessage"] = string.Format(AppResource.InventoryGalleryUnsupportedFile, file.FileName);
                    continue;
                }

                using var stream = new MemoryStream();
                await file.CopyToAsync(stream);
                stream.Position = 0;

                (string PublicId, string SecureUrl, string MediaType) uploadResult;
                try
                {
                    uploadResult = await _photoService.UploadStorefrontMediaToCloudinary(
                        file.FileName,
                        stream,
                        ProductMediaFolders.InventoryGalleryFolder,
                        mediaType);
                }
                catch (ApplicationException ex)
                {
                    _logger.LogWarning(ex, "Inventory gallery media upload failed for product {ProductId} and file {FileName}.", id, file.FileName);
                    TempData["InventoryGalleryErrorMessage"] = BuildInventoryGalleryUploadErrorMessage(ex);
                    break;
                }

                if (string.IsNullOrWhiteSpace(uploadResult.SecureUrl) || string.IsNullOrWhiteSpace(uploadResult.PublicId))
                {
                    TempData["InventoryGalleryErrorMessage"] = string.Format(AppResource.InventoryGalleryUploadFailedForFile, file.FileName);
                    continue;
                }

                var imageSeed = new ProductImageSeed
                {
                    CloudinaryPublicId = uploadResult.PublicId,
                    Url = uploadResult.SecureUrl,
                    ThumbnailUrl = mediaType == "video" ? null : uploadResult.SecureUrl,
                    AltText = string.IsNullOrWhiteSpace(altText) ? tepih.Name : (TextEncodingHelper.NormalizeInput(altText) ?? altText.Trim()),
                    MediaType = NormalizeMediaType(uploadResult.MediaType),
                    IsPrimary = !hasPrimary && mediaType == "image"
                };

                var createdImage = new ProductImage
                {
                    TepihId = tepih.Id,
                    CloudinaryPublicId = imageSeed.CloudinaryPublicId,
                    Url = imageSeed.Url,
                    ThumbnailUrl = imageSeed.ThumbnailUrl,
                    AltText = imageSeed.AltText,
                    MediaType = imageSeed.MediaType,
                    IsPrimary = imageSeed.IsPrimary,
                    SortOrder = nextSortOrder++,
                    Disabled = false,
                    CreatedUtc = DateTime.UtcNow
                };

                _context.ProductImages.Add(createdImage);
                tepih.ProductImages.Add(createdImage);
                uploadedImageSeeds.Add(imageSeed);
                hasPrimary = hasPrimary || imageSeed.IsPrimary;
                successfulUploads++;
            }

            var reusedImages = 0;
            var reuseScope = NormalizeInventoryGallerySyncScope(reuseForColorGroup ? "colorGroup" : reuseForGroup ? "group" : null);
            if (successfulUploads > 0)
            {
                await _context.SaveChangesAsync();
            }

            if ((reuseForGroup || reuseForColorGroup) && uploadedImageSeeds.Count > 0)
            {
                reusedImages = await CopyMissingInventoryGalleryToGroupMembersAsync(
                    tepih,
                    uploadedImageSeeds,
                    reuseScope == "colorGroup");

                if (reusedImages > 0)
                {
                    await _context.SaveChangesAsync();
                }
            }

            if (successfulUploads > 0)
            {
                var uploadMessage = successfulUploads == 1
                    ? AppResource.InventoryGalleryOneFileUploaded
                    : string.Format(AppResource.InventoryGalleryManyFilesUploaded, successfulUploads);

                TempData["InventoryGallerySuccessMessage"] = reusedImages > 0
                    ? $"{uploadMessage} {string.Format(AppResource.InventoryGalleryCopiedToRelatedProducts, reusedImages, DescribeInventoryGalleryScope(reuseScope))}"
                    : uploadMessage;
            }
            else if (TempData["InventoryGalleryErrorMessage"] == null)
            {
                TempData["InventoryGalleryErrorMessage"] = AppResource.InventoryGalleryNoFilesUploaded;
            }

            return RedirectToAction(nameof(Edit), new { id, returnUrl = safeReturnUrl });
        }

        private static string BuildInventoryGalleryUploadErrorMessage(Exception ex)
        {
            var detail = ExtractUploadFailureDetail(ex);

            if (ex.Message.Contains("Cloudinary is not configured", StringComparison.OrdinalIgnoreCase) ||
                ex.InnerException?.Message.Contains("Cloudinary is not configured", StringComparison.OrdinalIgnoreCase) == true)
            {
                return AppResource.InventoryGalleryCloudinaryNotConfigured;
            }

            return string.IsNullOrWhiteSpace(detail)
                ? AppResource.InventoryGalleryUploadError
                : string.Format(AppResource.InventoryGalleryUploadErrorWithDetail, detail);
        }

        private static string? ExtractUploadFailureDetail(Exception ex)
        {
            var candidates = new[]
            {
                ex.Message,
                ex.InnerException?.Message,
                ex.GetBaseException().Message
            };

            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                if (candidate.Contains("Failed to upload image to Cloudinary.", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains("Failed to upload media to Cloudinary.", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return candidate.Trim();
            }

            return null;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> SyncInventoryGalleryMedia(int id, List<int> selectedImageIds, string? scope)
        {
            var tepih = await _context.Tepisi
                .Include(t => t.ProductImages)
                .FirstOrDefaultAsync(t => t.Id == id && !t.Disabled);

            if (tepih == null)
            {
                return NotFound(AppResource.ProductNotFound);
            }

            if (selectedImageIds == null || selectedImageIds.Count == 0)
            {
                TempData["InventoryGalleryErrorMessage"] = AppResource.InventoryGalleryNoCheckedItems;
                return RedirectToAction(nameof(Edit), new { id });
            }

            var normalizedScope = NormalizeInventoryGallerySyncScope(scope);
            var groupProducts = await LoadInventoryGalleryGroupProductsAsync(tepih, normalizedScope == "colorGroup");
            if (groupProducts.Count < 2)
            {
                TempData["InventoryGalleryErrorMessage"] = string.Format(
                    AppResource.InventoryGalleryNoOtherProductsInScope,
                    DescribeInventoryGalleryScope(normalizedScope));
                return RedirectToAction(nameof(Edit), new { id });
            }

            var selectedIds = selectedImageIds.Distinct().ToHashSet();
            var sourceImages = tepih.ProductImages
                .Where(image =>
                    selectedIds.Contains(image.Id) &&
                    !image.Disabled &&
                    ProductMediaFolders.IsInventoryGalleryMedia(image.CloudinaryPublicId))
                .OrderByDescending(image => image.IsPrimary)
                .ThenBy(image => image.SortOrder)
                .ThenBy(image => image.Id)
                .Select(BuildImageSeed)
                .GroupBy(BuildImageIdentity, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();

            if (sourceImages.Count == 0)
            {
                TempData["InventoryGalleryErrorMessage"] = AppResource.InventoryGalleryNoActiveCheckedItems;
                return RedirectToAction(nameof(Edit), new { id });
            }

            var copiedImages = await CopyMissingInventoryGalleryToGroupMembersAsync(
                tepih,
                sourceImages,
                normalizedScope == "colorGroup");

            await _context.SaveChangesAsync();

            TempData["InventoryGallerySuccessMessage"] = copiedImages > 0
                ? string.Format(AppResource.InventoryGallerySyncedItems, copiedImages, DescribeInventoryGalleryScope(normalizedScope))
                : string.Format(AppResource.InventoryGalleryAlreadySynced, DescribeInventoryGalleryScope(normalizedScope));

            return RedirectToAction(nameof(Edit), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> SetPrimaryInventoryGalleryMedia(int id, int imageId)
        {
            var images = await _context.ProductImages
                .Where(image =>
                    image.TepihId == id &&
                    !image.Disabled &&
                    image.CloudinaryPublicId != null &&
                    image.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix))
                .ToListAsync();

            if (images.Count == 0)
            {
                return NotFound("No gallery media found.");
            }

            if (!images.Any(image => image.Id == imageId))
            {
                return NotFound("Gallery media not found.");
            }

            var selectedImage = images.First(image => image.Id == imageId);
            if (IsVideoMediaType(selectedImage.MediaType))
            {
                TempData["InventoryGalleryErrorMessage"] = AppResource.InventoryGalleryVideoCannotBePrimary;
                return RedirectToAction(nameof(Edit), new { id });
            }

            foreach (var image in images)
            {
                image.IsPrimary = image.Id == imageId;
            }

            await _context.SaveChangesAsync();
            TempData["InventoryGallerySuccessMessage"] = AppResource.InventoryGalleryPrimaryUpdated;
            return RedirectToAction(nameof(Edit), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> DeleteInventoryGalleryMedia(int id, int imageId, string? scope)
        {
            var tepih = await _context.Tepisi
                .AsNoTracking()
                .FirstOrDefaultAsync(product => product.Id == id && !product.Disabled);

            if (tepih == null)
            {
                return NotFound(AppResource.ProductNotFound);
            }

            var image = await _context.ProductImages
                .FirstOrDefaultAsync(productImage =>
                    productImage.Id == imageId &&
                    productImage.TepihId == id &&
                    !productImage.Disabled &&
                    productImage.CloudinaryPublicId != null &&
                    productImage.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix));

            if (image == null)
            {
                return NotFound("Gallery media not found.");
            }

            var normalizedScope = NormalizeInventoryGalleryDeleteScope(scope);
            var normalizedMediaType = NormalizeMediaType(image.MediaType);
            var imagesToDisable = new List<ProductImage> { image };

            if (normalizedScope != "single")
            {
                var targetProductIds = await _context.Tepisi
                    .Where(product =>
                        !product.Disabled &&
                        product.Name == tepih.Name &&
                        product.Model == tepih.Model &&
                        (normalizedScope != "colorGroup" || product.Color == tepih.Color))
                    .Select(product => product.Id)
                    .ToListAsync();

                imagesToDisable = await _context.ProductImages
                    .Where(productImage =>
                        !productImage.Disabled &&
                        targetProductIds.Contains(productImage.TepihId) &&
                        productImage.CloudinaryPublicId != null &&
                        productImage.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix) &&
                        productImage.CloudinaryPublicId == image.CloudinaryPublicId &&
                        productImage.MediaType == normalizedMediaType)
                    .ToListAsync();
            }

            var imageIdsToDisable = imagesToDisable
                .Select(productImage => productImage.Id)
                .Distinct()
                .ToList();

            var affectedProductIds = imagesToDisable
                .Select(productImage => productImage.TepihId)
                .Distinct()
                .ToList();

            var remainingImages = await _context.ProductImages
                .Where(productImage =>
                    affectedProductIds.Contains(productImage.TepihId) &&
                    !productImage.Disabled &&
                    !imageIdsToDisable.Contains(productImage.Id) &&
                    productImage.CloudinaryPublicId != null &&
                    productImage.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix))
                .OrderBy(productImage => productImage.TepihId)
                .ThenByDescending(productImage => productImage.IsPrimary)
                .ThenBy(productImage => productImage.SortOrder)
                .ToListAsync();

            try
            {
                var isSharedByOtherProducts = await _context.ProductImages
                    .AnyAsync(productImage =>
                        !productImage.Disabled &&
                        !imageIdsToDisable.Contains(productImage.Id) &&
                        productImage.CloudinaryPublicId != null &&
                        productImage.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix) &&
                        productImage.CloudinaryPublicId == image.CloudinaryPublicId &&
                        productImage.MediaType == normalizedMediaType);

                if (!isSharedByOtherProducts)
                {
                    await _photoService.DeleteMediaAsync(image.CloudinaryPublicId, normalizedMediaType);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete inventory gallery media {ImageId} from Cloudinary.", imageId);
                TempData["InventoryGalleryErrorMessage"] = AppResource.InventoryGalleryCloudinaryDeleteFailed;
            }

            foreach (var galleryImage in imagesToDisable)
            {
                galleryImage.Disabled = true;
                galleryImage.IsPrimary = false;
            }

            foreach (var affectedProductId in affectedProductIds)
            {
                var productImages = remainingImages
                    .Where(productImage => productImage.TepihId == affectedProductId)
                    .ToList();

                var hasPrimaryImage = productImages.Any(productImage =>
                    productImage.IsPrimary &&
                    !IsVideoMediaType(productImage.MediaType));

                if (hasPrimaryImage)
                {
                    continue;
                }

                var replacementPrimary = productImages
                    .FirstOrDefault(productImage => !IsVideoMediaType(productImage.MediaType));

                if (replacementPrimary != null)
                {
                    replacementPrimary.IsPrimary = true;
                }
            }

            await _context.SaveChangesAsync();

            TempData["InventoryGallerySuccessMessage"] = normalizedScope switch
            {
                "group" => string.Format(AppResource.InventoryGalleryDeletedGroup, affectedProductIds.Count),
                "colorGroup" => string.Format(AppResource.InventoryGalleryDeletedColorGroup, affectedProductIds.Count),
                _ => AppResource.InventoryGalleryDeletedSingle
            };

            return RedirectToAction(nameof(Edit), new { id });
        }

        [HttpGet]
        public async Task<IActionResult> InventoryGalleryMedia(int id)
        {
            if (!await CanViewProductGalleryAsync())
            {
                return Forbid();
            }

            var tepih = await _context.Tepisi
                .Include(product => product.ProductImages)
                .AsNoTracking()
                .FirstOrDefaultAsync(product => product.Id == id && !product.Disabled);

            if (tepih == null)
            {
                return NotFound();
            }

            TextEncodingHelper.DecodeProductForDisplay(tepih);

            var galleryItems = tepih.ProductImages
                .Where(image => !image.Disabled && ProductMediaFolders.IsInventoryGalleryMedia(image.CloudinaryPublicId))
                .OrderByDescending(image => image.IsPrimary && !IsVideoMediaType(image.MediaType))
                .ThenBy(image => image.SortOrder)
                .ThenBy(image => image.Id)
                .Select(image => new
                {
                    id = image.Id,
                    url = image.Url,
                    thumbnailUrl = image.ThumbnailUrl,
                    altText = image.AltText,
                    mediaType = NormalizeMediaType(image.MediaType),
                    isPrimary = image.IsPrimary,
                    sortOrder = image.SortOrder
                })
                .ToList();

            return Json(new
            {
                productId = tepih.Id,
                name = tepih.Name,
                model = tepih.Model,
                items = galleryItems
            });
        }

        private static int CalculateAvailableQuantity(Tepih tepih)
        {
            return Math.Max(DzakHelper.CalculateEffectiveQuantity(tepih.Quantity, tepih.Dzaks) - tepih.ReservedQuantity, 0);
        }

        private async Task<int> GetRemainingPoMjeriLengthAsync(Tepih product)
        {
            if (!product.PoMjeri || !product.Length.HasValue)
            {
                return product.Length ?? 0;
            }

            var sales = await _context.Prodaje
                .IgnoreQueryFilters()
                // Archived completed sales still represent material that was cut and cannot become available again.
                .Where(sale => sale.TepihId == product.Id && !sale.IsReservation)
                .AsNoTracking()
                .ToListAsync();

            var restoredLength = await _context.CustomerProductRefunds
                .AsNoTracking()
                .Where(refund => refund.TepihId == product.Id && refund.PoMjeri)
                .SumAsync(refund => (int?)refund.ConsumedLength * refund.Quantity) ?? 0;

            return Math.Min(
                product.Length.Value,
                PoMjeriHelper.CalculateRemainingLength(product, sales) + restoredLength);
        }

        private async Task<Dictionary<int, int>> LoadRemainingPoMjeriLengthsAsync(IEnumerable<int> productIds)
        {
            var ids = productIds.Distinct().ToList();
            if (ids.Count == 0)
            {
                return new Dictionary<int, int>();
            }

            var products = await _context.Tepisi
                .Where(product => ids.Contains(product.Id))
                .Select(product => new { product.Id, product.PoMjeri, product.Length })
                .ToListAsync();

            var consumedByProduct = await _context.Prodaje
                .IgnoreQueryFilters()
                // Only reservations are excluded; archived sales must keep consuming the original material.
                .Where(sale => ids.Contains(sale.TepihId) && !sale.IsReservation)
                .GroupBy(sale => sale.TepihId)
                .Select(group => new
                {
                    TepihId = group.Key,
                    ConsumedLength = group.Sum(sale => (sale.ConsumedLength ?? sale.CustomLength ?? 0) * sale.Quantity)
                })
                .ToDictionaryAsync(item => item.TepihId, item => item.ConsumedLength);

            var restoredByProduct = await _context.CustomerProductRefunds
                .AsNoTracking()
                .Where(refund => ids.Contains(refund.TepihId) && refund.PoMjeri)
                .GroupBy(refund => refund.TepihId)
                .Select(group => new
                {
                    TepihId = group.Key,
                    RestoredLength = group.Sum(refund => (refund.ConsumedLength ?? 0) * refund.Quantity)
                })
                .ToDictionaryAsync(item => item.TepihId, item => item.RestoredLength);

            return products.ToDictionary(
                product => product.Id,
                product =>
                {
                    if (!product.PoMjeri || !product.Length.HasValue)
                    {
                        return product.Length ?? 0;
                    }

                    consumedByProduct.TryGetValue(product.Id, out var consumedLength);
                    restoredByProduct.TryGetValue(product.Id, out var restoredLength);
                    return Math.Clamp(product.Length.Value - consumedLength + restoredLength, 0, product.Length.Value);
                });
        }

        private int GetSessionConsumedLength(int productId, string? excludeLineId = null)
        {
            return GetScannedProducts()
                .Where(item => item.PoMjeri && item.Id == productId && item.LineId != excludeLineId)
                .Sum(item => (item.ConsumedLengthPerUnit ?? 0) * item.Quantity);
        }

        private async Task<int> GetSessionAwareRemainingLengthAsync(Tepih product, string? excludeLineId = null)
        {
            var remainingLength = await GetRemainingPoMjeriLengthAsync(product);
            var sessionConsumedLength = GetSessionConsumedLength(product.Id, excludeLineId);
            return Math.Max(remainingLength - sessionConsumedLength, 0);
        }

        private static void RecalculateScannedProductTotals(ScannedProductViewModel item)
        {
            item.M2Total = item.M2PerUnit.HasValue
                ? DecimalPrecision.Round(item.M2PerUnit.Value * item.Quantity)
                : null;

            item.PriceTotal = InventoryPricingHelper.CalculateDiscountedLineTotal(
                item.PerM2,
                item.PoMjeri,
                item.Price,
                item.Width,
                item.Length,
                item.Quantity,
                item.Rabat);
        }

        private async Task ResetTemporaryScannedProductPricingAsync(List<ScannedProductViewModel> scannedProducts)
        {
            var existingSaleIds = scannedProducts
                .Where(product => product.ExistingSaleId.HasValue)
                .Select(product => product.ExistingSaleId!.Value)
                .Distinct()
                .ToList();
            var existingSalePricing = new Dictionary<int, (decimal Price, decimal? Rabat)>();
            if (existingSaleIds.Count > 0)
            {
                var existingSales = await _context.Prodaje
                    .AsNoTracking()
                    .Where(sale => existingSaleIds.Contains(sale.Id))
                    .Select(sale => new { sale.Id, sale.Price, sale.Rabat })
                    .ToListAsync();
                existingSalePricing = existingSales.ToDictionary(
                    sale => sale.Id,
                    sale => (sale.Price, sale.Rabat));
            }

            var productIds = scannedProducts
                .Where(product => !product.ExistingSaleId.HasValue)
                .Select(product => product.Id)
                .Distinct()
                .ToList();
            var inventoryPrices = productIds.Count == 0
                ? new Dictionary<int, decimal>()
                : await _context.Tepisi
                    .AsNoTracking()
                    .Where(product => productIds.Contains(product.Id))
                    .Select(product => new { product.Id, product.Price })
                    .ToDictionaryAsync(product => product.Id, product => product.Price);

            foreach (var scannedProduct in scannedProducts)
            {
                // Later products always retain the price entered in the modal.
                if (scannedProduct.IsLaterProduct)
                {
                    continue;
                }

                if (scannedProduct.ExistingSaleId is { } existingSaleId)
                {
                    if (!existingSalePricing.TryGetValue(existingSaleId, out var salePricing))
                    {
                        continue;
                    }

                    scannedProduct.Price = salePricing.Price;
                    scannedProduct.Rabat = salePricing.Rabat;
                }
                else
                {
                    if (!inventoryPrices.TryGetValue(scannedProduct.Id, out var inventoryPrice))
                    {
                        continue;
                    }

                    scannedProduct.Price = inventoryPrice;
                    // The buyer or general-product Rabat is reapplied after the reset.
                    scannedProduct.Rabat = null;
                }

                RecalculateScannedProductTotals(scannedProduct);
                if (scannedProduct.IsDirectSaleProduct)
                {
                    scannedProduct.DirectSaleOriginalTotal = scannedProduct.PriceTotal;
                }
            }
        }

        private static bool TryParseDirectSaleProductType(string? value, out bool perM2, out bool poMjeri)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case DirectSaleTypePerUnit:
                case "unit":
                    perM2 = false;
                    poMjeri = false;
                    return true;
                case DirectSaleTypePerM2:
                case "m2":
                    perM2 = true;
                    poMjeri = false;
                    return true;
                case DirectSaleTypePerMeasure:
                case "pomjeri":
                    perM2 = true;
                    poMjeri = true;
                    return true;
                default:
                    perM2 = false;
                    poMjeri = false;
                    return false;
            }
        }

        private static ScannedProductViewModel BuildDirectSaleScannedProduct(
            Tepih item,
            int quantity)
        {
            var scannedProduct = new ScannedProductViewModel
            {
                LineId = Guid.NewGuid().ToString("N"),
                Id = item.Id,
                ProductNumber = item.ProductNumber,
                Model = item.Model,
                Name = item.Name,
                Warehouse = item.Warehouse,
                Quantity = quantity,
                Length = item.Length,
                Width = item.Width,
                OriginalLength = item.Length,
                OriginalWidth = item.Width,
                RemainingLength = item.PoMjeri ? item.Length : null,
                RemainingWidth = item.PoMjeri ? item.Width : null,
                ConsumedLengthPerUnit = item.PoMjeri && item.Width.HasValue && item.Length.HasValue
                    ? PoMjeriHelper.CalculateConsumedLengthPerUnit(item.Width.Value, item.Width.Value, item.Length.Value)
                    : null,
                MaxAvailableQuantity = quantity,
                M2PerUnit = PoMjeriHelper.CalculateM2PerUnit(item.PerM2, item.Width, item.Length),
                Color = item.Color,
                Price = item.Price,
                GeneralRabat = item.GeneralRabat,
                PerM2 = item.PerM2,
                PoMjeri = item.PoMjeri,
                IsDirectSaleProduct = item.CreatedForDirectSale && !item.IsLaterProduct,
                IsLaterProduct = item.IsLaterProduct,
                UnID = item.UnID
            };

            RecalculateScannedProductTotals(scannedProduct);
            if (scannedProduct.IsDirectSaleProduct)
            {
                scannedProduct.DirectSaleOriginalTotal = scannedProduct.PriceTotal;
            }
            return scannedProduct;
        }

        private async Task<ScannedProductViewModel> BuildRegularScannedProductAsync(Tepih item)
        {
            var scannedProduct = new ScannedProductViewModel
            {
                LineId = Guid.NewGuid().ToString("N"),
                Id = item.Id,
                ProductNumber = item.ProductNumber,
                Model = item.Model,
                Name = item.Name,
                Warehouse = item.Warehouse,
                Quantity = 1,
                Length = item.Length,
                Width = item.Width,
                OriginalLength = item.Length,
                OriginalWidth = item.Width,
                M2PerUnit = PoMjeriHelper.CalculateM2PerUnit(item.PerM2, item.Width, item.Length),
                Color = item.Color,
                Price = await ResolveScannedProductPriceAsync(item),
                GeneralRabat = item.GeneralRabat,
                PerM2 = item.PerM2,
                PoMjeri = item.PoMjeri,
                HasDzakInventory = item.Dzaks?.Any() == true,
                UnID = item.UnID
            };

            RecalculateScannedProductTotals(scannedProduct);
            return scannedProduct;
        }

        // A legacy/outlier record may have 0.00 even though its established price group has
        // a nonzero price. Keep legitimate all-zero groups unchanged, but never sell an outlier free.
        private async Task<decimal> ResolveScannedProductPriceAsync(Tepih product)
        {
            if (product.Price != 0m)
            {
                return product.Price;
            }

            var productNumber = product.ProductNumber?.Trim().ToUpperInvariant();
            var productName = product.Name?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(productNumber) || string.IsNullOrWhiteSpace(productName))
            {
                return product.Price;
            }

            var groupProducts = _context.Tepisi
                .AsNoTracking()
                .Where(candidate =>
                    !candidate.Disabled &&
                    !candidate.CreatedForDirectSale &&
                    candidate.Price > 0m &&
                    candidate.ProductNumber != null &&
                    candidate.Name != null &&
                    candidate.ProductNumber.Trim().ToUpper() == productNumber &&
                    candidate.Name.Trim().ToUpper() == productName);

            if (ProductPriceGroupHelper.IsPerUnit(product.PerM2, product.PoMjeri))
            {
                groupProducts = groupProducts.Where(candidate =>
                    !candidate.PerM2 &&
                    !candidate.PoMjeri &&
                    candidate.Width == product.Width &&
                    candidate.Length == product.Length);
            }
            else
            {
                groupProducts = groupProducts.Where(candidate => candidate.PerM2 || candidate.PoMjeri);
            }

            var establishedGroupPrice = await groupProducts
                .OrderBy(candidate => candidate.Id)
                .Select(candidate => (decimal?)candidate.Price)
                .FirstOrDefaultAsync();

            return establishedGroupPrice ?? product.Price;
        }

        private async Task<ScannedProductViewModel> BuildPoMjeriScannedProductAsync(Tepih product, int customWidth, int customLength)
        {
            var remainingLength = await GetRemainingPoMjeriLengthAsync(product);
            var sessionAwareRemainingLength = await GetSessionAwareRemainingLengthAsync(product);
            var remainingWidth = product.Width ?? 0;
            var consumedLengthPerUnit = PoMjeriHelper.CalculateConsumedLengthPerUnit(remainingWidth, customWidth, customLength);
            var maxAvailableQuantity = PoMjeriHelper.CalculateMaxAvailableQuantity(remainingWidth, sessionAwareRemainingLength, customWidth, customLength);

            if (maxAvailableQuantity < 1)
            {
                throw new InvalidOperationException("Nema dovoljno preostale dužine za traženi komad.");
            }

            var resolvedPrice = await ResolvePoMjeriRateAsync(product, customWidth);

            var scannedProduct = new ScannedProductViewModel
            {
                LineId = Guid.NewGuid().ToString("N"),
                Id = product.Id,
                ProductNumber = product.ProductNumber,
                Model = product.Model,
                Name = product.Name,
                Warehouse = product.Warehouse,
                Quantity = 1,
                Length = customLength,
                Width = customWidth,
                OriginalLength = product.Length,
                OriginalWidth = product.Width,
                RemainingLength = remainingLength,
                RemainingWidth = product.Width,
                ConsumedLengthPerUnit = consumedLengthPerUnit,
                MaxAvailableQuantity = maxAvailableQuantity,
                M2PerUnit = PoMjeriHelper.CalculateM2PerUnit(true, customWidth, customLength),
                Color = product.Color,
                Price = resolvedPrice,
                GeneralRabat = product.GeneralRabat,
                PerM2 = true,
                PoMjeri = true,
                UnID = product.UnID
            };

            RecalculateScannedProductTotals(scannedProduct);
            return scannedProduct;
        }

        private async Task<decimal> ResolvePoMjeriRateAsync(Tepih product, int customWidth)
        {
            if (!product.PoMjeri)
            {
                return product.Price;
            }

            var resolvedPrice = await _context.Tepisi
                .AsNoTracking()
                .Where(candidate =>
                    !candidate.Disabled &&
                    candidate.PoMjeri &&
                    candidate.Name == product.Name &&
                    candidate.ProductNumber == product.ProductNumber &&
                    candidate.Model == product.Model &&
                    candidate.Color == product.Color &&
                    candidate.Width.HasValue &&
                    candidate.Width.Value >= customWidth)
                .OrderBy(candidate => candidate.Width)
                .ThenBy(candidate => candidate.Id)
                .Select(candidate => candidate.Price)
                .FirstOrDefaultAsync();

            return resolvedPrice > 0 ? resolvedPrice : product.Price;
        }

        private async Task<List<Tepih>> LoadInventoryGalleryGroupProductsAsync(Tepih product, bool sameColor = false)
        {
            return await _context.Tepisi
                .Where(tepih =>
                    !tepih.Disabled &&
                    tepih.Name == product.Name &&
                    tepih.Model == product.Model &&
                    (!sameColor || tepih.Color == product.Color))
                .OrderBy(tepih => tepih.Id)
                .ToListAsync();
        }

        private async Task<int> CopyMissingInventoryGalleryToGroupMembersAsync(
            Tepih sourceProduct,
            IReadOnlyCollection<ProductImageSeed> sourceImages,
            bool sameColor = false)
        {
            if (sourceImages.Count == 0)
            {
                return 0;
            }

            var targetProducts = await _context.Tepisi
                .AsNoTracking()
                .Where(product =>
                    !product.Disabled &&
                    product.Id != sourceProduct.Id &&
                    product.Name == sourceProduct.Name &&
                    product.Model == sourceProduct.Model &&
                    (!sameColor || product.Color == sourceProduct.Color))
                .Select(product => new
                {
                    product.Id,
                    product.Name
                })
                .ToListAsync();

            if (targetProducts.Count == 0)
            {
                return 0;
            }

            var orderedImages = sourceImages
                .Where(image => !string.IsNullOrWhiteSpace(image.Url))
                .OrderByDescending(image => image.IsPrimary && !IsVideoMediaType(image.MediaType))
                .ThenBy(image => image.CloudinaryPublicId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var copiedImages = 0;

            foreach (var targetProduct in targetProducts)
            {
                var activeImages = await _context.ProductImages
                    .Where(image =>
                        !image.Disabled &&
                        image.TepihId == targetProduct.Id &&
                        image.CloudinaryPublicId != null &&
                        image.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix))
                    .ToListAsync();

                var existingKeys = new HashSet<string>(
                    activeImages.Select(BuildImageIdentity),
                    StringComparer.OrdinalIgnoreCase);

                var hasPrimary = activeImages.Any(image => image.IsPrimary && !IsVideoMediaType(image.MediaType));
                var nextSortOrder = activeImages.Any() ? activeImages.Max(image => image.SortOrder) + 1 : 1;

                foreach (var sourceImage in orderedImages)
                {
                    var imageKey = BuildImageIdentity(sourceImage);
                    if (string.IsNullOrWhiteSpace(imageKey) || existingKeys.Contains(imageKey))
                    {
                        continue;
                    }

                    var copiedImage = new ProductImage
                    {
                        TepihId = targetProduct.Id,
                        CloudinaryPublicId = sourceImage.CloudinaryPublicId,
                        Url = sourceImage.Url,
                        ThumbnailUrl = sourceImage.ThumbnailUrl,
                        AltText = string.IsNullOrWhiteSpace(sourceImage.AltText) ? targetProduct.Name : sourceImage.AltText,
                        IsPrimary = !hasPrimary && !IsVideoMediaType(sourceImage.MediaType),
                        MediaType = NormalizeMediaType(sourceImage.MediaType),
                        SortOrder = nextSortOrder++,
                        Disabled = false,
                        CreatedUtc = DateTime.UtcNow
                    };

                    _context.ProductImages.Add(copiedImage);
                    existingKeys.Add(imageKey);
                    hasPrimary = hasPrimary || copiedImage.IsPrimary;
                    copiedImages++;
                }
            }

            return copiedImages;
        }

        private static string NormalizeInventoryGallerySyncScope(string? scope)
        {
            return string.Equals(scope, "colorGroup", StringComparison.OrdinalIgnoreCase)
                ? "colorGroup"
                : "group";
        }

        private static string NormalizeInventoryGalleryDeleteScope(string? scope)
        {
            if (string.Equals(scope, "group", StringComparison.OrdinalIgnoreCase))
            {
                return "group";
            }

            if (string.Equals(scope, "colorGroup", StringComparison.OrdinalIgnoreCase))
            {
                return "colorGroup";
            }

            return "single";
        }

        private static string DescribeInventoryGalleryScope(string scope)
        {
            return string.Equals(scope, "colorGroup", StringComparison.OrdinalIgnoreCase)
                ? AppResource.InventoryGalleryScopeNameModelColor
                : AppResource.InventoryGalleryScopeNameModel;
        }

        private static ProductImageSeed BuildImageSeed(ProductImage image)
        {
            return new ProductImageSeed
            {
                CloudinaryPublicId = image.CloudinaryPublicId,
                Url = image.Url,
                ThumbnailUrl = image.ThumbnailUrl,
                AltText = image.AltText,
                IsPrimary = image.IsPrimary,
                MediaType = NormalizeMediaType(image.MediaType)
            };
        }

        private static string BuildImageIdentity(ProductImage image)
        {
            var mediaType = NormalizeMediaType(image.MediaType);
            return !string.IsNullOrWhiteSpace(image.CloudinaryPublicId)
                ? $"{mediaType}:{image.CloudinaryPublicId.Trim()}"
                : $"{mediaType}:{image.Url.Trim()}";
        }

        private static string BuildImageIdentity(ProductImageSeed image)
        {
            var mediaType = NormalizeMediaType(image.MediaType);
            return !string.IsNullOrWhiteSpace(image.CloudinaryPublicId)
                ? $"{mediaType}:{image.CloudinaryPublicId.Trim()}"
                : $"{mediaType}:{image.Url.Trim()}";
        }

        private static bool IsVideoMediaType(string? mediaType)
        {
            return string.Equals(mediaType, "video", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeMediaType(string? mediaType)
        {
            return IsVideoMediaType(mediaType) ? "video" : "image";
        }

        private static List<StorefrontProductImageViewModel> MapProductImages(IEnumerable<ProductImage>? productImages)
        {
            return productImages?
                .Where(image => !image.Disabled && ProductMediaFolders.IsInventoryGalleryMedia(image.CloudinaryPublicId))
                .OrderBy(image => image.SortOrder)
                .Select(image => new StorefrontProductImageViewModel
                {
                    Id = image.Id,
                    Url = image.Url,
                    ThumbnailUrl = image.ThumbnailUrl,
                    AltText = image.AltText,
                    MediaType = NormalizeMediaType(image.MediaType),
                    IsPrimary = image.IsPrimary,
                    SortOrder = image.SortOrder
                })
                .ToList() ?? new List<StorefrontProductImageViewModel>();
        }

        private async Task<List<StorefrontProductImageViewModel>> LoadProductImagesAsync(int productId)
        {
            var productImages = await _context.ProductImages
                .Where(image =>
                    image.TepihId == productId &&
                    !image.Disabled &&
                    image.CloudinaryPublicId != null &&
                    image.CloudinaryPublicId.StartsWith(ProductMediaFolders.InventoryGalleryFolderPrefix))
                .OrderBy(image => image.SortOrder)
                .AsNoTracking()
                .ToListAsync();

            return MapProductImages(productImages);
        }

        private async Task<string?> ResolveSlugAsync(int productId, EditTepihViewModel tepihVM, Tepih existingProduct)
        {
            var isCustomSlug = !string.IsNullOrWhiteSpace(tepihVM.Slug);
            var requestedSlug = isCustomSlug
                ? ProductSlugHelper.NormalizeSlug(tepihVM.Slug)
                : await ProductSlugHelper.GenerateUniqueSlugAsync(
                    _context.Tepisi.AsQueryable(),
                    new Tepih
                    {
                        Id = productId,
                        Name = tepihVM.Name,
                        ProductNumber = tepihVM.ProductNumber,
                        Model = tepihVM.Model,
                        Width = tepihVM.Width,
                        Length = tepihVM.Length,
                        Color = tepihVM.Color,
                        UnID = existingProduct.UnID
                    },
                    excludedProductId: productId);

            if (string.IsNullOrWhiteSpace(requestedSlug))
            {
                requestedSlug = await ProductSlugHelper.GenerateUniqueSlugAsync(
                    _context.Tepisi.AsQueryable(),
                    existingProduct,
                    excludedProductId: productId);
            }

            if (!isCustomSlug)
            {
                return requestedSlug;
            }

            var slugExists = await _context.Tepisi
                .AnyAsync(product => product.Id != productId && product.Slug == requestedSlug);

            if (slugExists)
            {
                ModelState.AddModelError(nameof(EditTepihViewModel.Slug), "Slug must be unique.");
                return null;
            }

            return requestedSlug;
        }

        private sealed class ProductImageSeed
        {
            public string CloudinaryPublicId { get; init; } = string.Empty;
            public string Url { get; init; } = string.Empty;
            public string? ThumbnailUrl { get; init; }
            public string? AltText { get; init; }
            public bool IsPrimary { get; init; }
            public string MediaType { get; init; } = "image";
        }

        private static long _scannedProductActivitySeed = DateTime.UtcNow.Ticks;
        private const string ScannedProductsSessionKey = "scannedProducts";

        private static long NextScannedProductActivityOrder()
        {
            return System.Threading.Interlocked.Increment(ref _scannedProductActivitySeed);
        }

        public List<ScannedProductViewModel> GetScannedProducts()
        {
            var serialized = HttpContext.Session.GetString(ScannedProductsSessionKey);

            if (string.IsNullOrWhiteSpace(serialized))
                return new List<ScannedProductViewModel>();

            try
            {
                var items = JsonConvert.DeserializeObject<List<ScannedProductViewModel>>(serialized)
                    ?? new List<ScannedProductViewModel>();
                var sessionNeedsRefresh = false;
                var fallbackActivityOrder = NextScannedProductActivityOrder();

                for (var index = 0; index < items.Count; index++)
                {
                    var item = items[index];

                    item.LineId ??= Guid.NewGuid().ToString("N");
                    item.OriginalWidth ??= item.Width;
                    item.OriginalLength ??= item.Length;
                    item.DzakAllocations ??= new List<DzakAllocationItemViewModel>();
                    if (item.ActivityOrder <= 0)
                    {
                        item.ActivityOrder = fallbackActivityOrder - index;
                        sessionNeedsRefresh = true;
                    }

                    if (item.PoMjeri)
                    {
                        item.MaxAvailableQuantity = Math.Max(item.MaxAvailableQuantity, item.Quantity);
                    }
                }

                var productIds = items
                    .Where(item => item.Id > 0)
                    .Select(item => item.Id)
                    .Distinct()
                    .ToList();

                if (productIds.Count > 0)
                {
                    var productDetailsById = _context.Tepisi
                        .AsNoTracking()
                        .Where(product => productIds.Contains(product.Id))
                        .Select(product => new { product.Id, product.GeneralRabat, product.Warehouse })
                        .ToDictionary(product => product.Id);

                    var dzakProductIds = _context.Dzaks
                        .AsNoTracking()
                        .Where(dzak => productIds.Contains(dzak.TepihId))
                        .Select(dzak => dzak.TepihId)
                        .Distinct()
                        .ToHashSet();

                    foreach (var item in items)
                    {
                        if (productDetailsById.TryGetValue(item.Id, out var productDetails) &&
                            item.GeneralRabat != productDetails.GeneralRabat)
                        {
                            item.GeneralRabat = productDetails.GeneralRabat;
                            sessionNeedsRefresh = true;
                        }

                        if (productDetailsById.TryGetValue(item.Id, out productDetails) &&
                            !string.Equals(item.Warehouse, productDetails.Warehouse, StringComparison.OrdinalIgnoreCase))
                        {
                            item.Warehouse = productDetails.Warehouse;
                            sessionNeedsRefresh = true;
                        }

                        item.HasDzakInventory = item.IsDzakSale ||
                            (!item.ExistingSaleId.HasValue && dzakProductIds.Contains(item.Id));
                    }
                }

                var orderedItems = items
                    .OrderByDescending(item => item.ActivityOrder)
                    .ToList();

                if (sessionNeedsRefresh)
                {
                    HttpContext.Session.SetString(ScannedProductsSessionKey, JsonConvert.SerializeObject(orderedItems));
                }

                return orderedItems;
            }
            catch (System.Text.Json.JsonException ex) // provjeriti da li je odgovarajuci prefix
            {
                _logger.LogWarning(ex, "Failed to deserialize scanned products from session.");
                return new List<ScannedProductViewModel>();
            }
        }

        private async Task<(bool Success, bool IsBusy, string? Code, string? DisplayName, string ErrorMessage)> TryStartLiveCartDisplayAsync(
            int displayId,
            CancellationToken cancellationToken)
        {
            var minimumLastSeenUtc = DateTime.UtcNow.AddSeconds(-35);
            var display = await _context.LiveCartDisplayDevices
                .AsNoTracking()
                .SingleOrDefaultAsync(device => device.Id == displayId &&
                                          device.PairedUtc != null &&
                                          device.DisplayName != null &&
                                          device.LastSeenUtc >= minimumLastSeenUtc,
                    cancellationToken);
            if (display is null)
            {
                return (
                    false,
                    false,
                    null,
                    null,
                    GetLocalizedText("LiveCartDisplayUnavailable", "This TV is no longer available. Open the display page on the TV and try again."));
            }

            var currentCode = HttpContext.Session.GetString(LiveCartDisplayCodeSessionKey);
            if (_liveCartDisplayService.IsDisplayActive(display.Id, currentCode))
            {
                return (
                    false,
                    true,
                    null,
                    null,
                    GetLocalizedText("LiveCartDisplayBusy", "This TV is already displaying another cart."));
            }

            var displaySession = _liveCartDisplayService.CreateOrRefresh(currentCode, display.Id);
            HttpContext.Session.SetString(LiveCartDisplayCodeSessionKey, displaySession.Code);
            HttpContext.Session.SetInt32(LiveCartDisplayDeviceSessionKey, display.Id);
            PublishLiveCartDisplay(displaySession.Code);

            return (true, false, displaySession.Code, display.DisplayName, string.Empty);
        }

        private bool PublishLiveCartDisplay(string code)
        {
            var lines = GetScannedProducts()
                .OrderByDescending(product => product.ActivityOrder)
                .Select(product =>
                {
                    var rabat = Math.Clamp(product.Rabat ?? product.GeneralRabat, 0m, 100m);
                    var discountedPrice = DecimalPrecision.Round(product.Price * (1m - rabat / 100m));
                    var size = product.Width is > 0 && product.Length is > 0
                        ? $"{product.Width}x{product.Length}"
                        : string.Empty;

                    return new LiveCartDisplayLine(
                        product.LineId,
                        product.ActivityOrder,
                        product.ProductNumber ?? string.Empty,
                        product.Name ?? string.Empty,
                        size,
                        product.Quantity,
                        product.Price,
                        rabat,
                        discountedPrice,
                        product.PriceTotal);
                })
                .ToList();

            var snapshot = new LiveCartDisplaySnapshot(
                lines,
                lines.Sum(line => line.Quantity),
                lines.Sum(line => line.TotalPrice),
                DateTimeOffset.UtcNow);

            return _liveCartDisplayService.TryPublish(code, snapshot);
        }

        private bool PublishActiveLiveCartDisplay()
        {
            var code = HttpContext.Session.GetString(LiveCartDisplayCodeSessionKey);
            if (!string.IsNullOrWhiteSpace(code) && PublishLiveCartDisplay(code))
            {
                return true;
            }

            ClearLiveCartDisplaySession();
            return false;
        }

        private void EndActiveLiveCartDisplay()
        {
            var code = HttpContext.Session.GetString(LiveCartDisplayCodeSessionKey);
            if (!string.IsNullOrWhiteSpace(code))
            {
                _liveCartDisplayService.EndSession(code);
            }

            ClearLiveCartDisplaySession();
        }

        private void ClearLiveCartDisplaySession()
        {
            HttpContext.Session.Remove(LiveCartDisplayCodeSessionKey);
            HttpContext.Session.Remove(LiveCartDisplayDeviceSessionKey);
        }

        private string GetOrCreatePurchaseSubmissionToken()
        {
            var existingToken = HttpContext.Session.GetString(PurchaseSubmissionTokenSessionKey);
            if (!string.IsNullOrWhiteSpace(existingToken) && Guid.TryParseExact(existingToken, "N", out _))
            {
                return existingToken;
            }

            var token = Guid.NewGuid().ToString("N");
            HttpContext.Session.SetString(PurchaseSubmissionTokenSessionKey, token);
            return token;
        }

        private bool HasCurrentPurchaseSubmissionToken(string? submittedToken)
        {
            var sessionToken = HttpContext.Session.GetString(PurchaseSubmissionTokenSessionKey);
            return !string.IsNullOrWhiteSpace(sessionToken) &&
                   !string.IsNullOrWhiteSpace(submittedToken) &&
                   string.Equals(sessionToken, submittedToken.Trim(), StringComparison.Ordinal);
        }

        private static bool IsDuplicatePurchaseSubmission(DbUpdateException exception)
        {
            for (Exception? current = exception; current != null; current = current.InnerException)
            {
                if (current is SqlException { Number: 2601 or 2627 } sqlException &&
                    (sqlException.Message.Contains("IX_PurchaseSubmissions_Token", StringComparison.OrdinalIgnoreCase) ||
                     sqlException.Message.Contains("PurchaseSubmissions", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        private string BuildSellerName()
        {
            var firstName = User.FindFirstValue(ClaimTypes.GivenName);
            var lastName = User.FindFirstValue(ClaimTypes.Surname);
            var fullName = $"{firstName} {lastName}".Trim();

            return string.IsNullOrWhiteSpace(fullName)
                ? (User.Identity?.Name ?? "Staff")
                : fullName;
        }

        private static string BuildStockUnavailableMessage(
            Tepih product,
            int requestedQuantity,
            int? availableQuantityOverride = null)
        {
            var availableQuantity = availableQuantityOverride ?? CalculateAvailableQuantity(product);
            return $"Nema dovoljno raspolozive količine za proizvod {product.Name} ({product.ProductNumber}). Traženo: {requestedQuantity}, dostupno: {availableQuantity}.";
        }

        private static string TruncateValue(string value, int maxLength)
        {
            return value.Length <= maxLength ? value : value[..maxLength];
        }

        private static string BuildSafeExportFileName(string baseName, string extension)
        {
            var normalizedBaseName = string.IsNullOrWhiteSpace(baseName) ? "export" : baseName.Trim();

            foreach (var invalidChar in System.IO.Path.GetInvalidFileNameChars())
            {
                normalizedBaseName = normalizedBaseName.Replace(invalidChar, '-');
            }

            return $"{normalizedBaseName}.{extension}";
        }

        private static bool HasScannedTableExportData(ScannedTableExportRequest? request)
        {
            return request != null &&
                   request.ColumnHeaders != null &&
                   request.ColumnHeaders.Count > 0 &&
                   request.Rows != null &&
                   request.Rows.Count > 0;
        }

        private static bool IsExcelHeader(string? actualHeader, string expectedHeader)
        {
            return string.Equals(actualHeader?.Trim(), expectedHeader.Trim(), StringComparison.CurrentCultureIgnoreCase);
        }

        private static decimal? TryParseExcelDecimal(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var cleaned = new string(value
                .Where(character => char.IsDigit(character) || character is '.' or ',' or '-')
                .ToArray());

            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return null;
            }

            if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedInvariant))
            {
                return parsedInvariant;
            }

            if (decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.CurrentCulture, out var parsedCurrentCulture))
            {
                return parsedCurrentCulture;
            }

            return null;
        }

        private static int? TryParseExcelInteger(string? value)
        {
            var parsedDecimal = TryParseExcelDecimal(value);
            if (!parsedDecimal.HasValue)
            {
                return null;
            }

            return Convert.ToInt32(Math.Round(parsedDecimal.Value, MidpointRounding.AwayFromZero));
        }

        private string GetLocalizedText(string key, string fallback)
        {
            return AppResource.ResourceManager.GetString(key) ?? fallback;
        }

        private async Task DeleteDirectSaleProductsIfUnusedAsync(
            IEnumerable<int> productIds,
            IEnumerable<ScannedProductViewModel>? remainingSessionProducts = null)
        {
            var distinctIds = productIds
                .Distinct()
                .ToList();

            if (distinctIds.Count == 0)
            {
                return;
            }

            var remainingIds = remainingSessionProducts?
                .Where(item => item.IsNonInventoryDirectSaleProduct)
                .Select(item => item.Id)
                .ToHashSet() ?? new HashSet<int>();

            var candidates = await _context.Tepisi
                .Where(product => distinctIds.Contains(product.Id) && product.CreatedForDirectSale)
                .ToListAsync();

            foreach (var candidate in candidates)
            {
                if (remainingIds.Contains(candidate.Id))
                {
                    continue;
                }

                var hasSales = await _context.Prodaje
                    .IgnoreQueryFilters()
                    .AnyAsync(sale => sale.TepihId == candidate.Id && !sale.Disabled);

                if (!hasSales)
                {
                    _context.Tepisi.Remove(candidate);
                }
            }

            if (_context.ChangeTracker.HasChanges())
            {
                await _context.SaveChangesAsync();
            }
        }


        private async Task<List<string>> GetDistinctSalesCustomerNamesAsync()
        {
            var rawNames = await _context.Prodaje
                .AsNoTracking()
                .Select(sale => sale.CustomerFullName)
                .ToListAsync();

            return rawNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> ScannedProductsToBePurchased(bool preservePrices = false)
        {
            var saleEditContext = SaleEditSession.Get(HttpContext.Session);
            var scannedProductsOverview = new ScannedProductsOverviewViewModel
            {
                FullName = saleEditContext?.CustomerFullName ?? string.Empty,
                PlannedPaymentType = saleEditContext?.PlannedPaymentType,
                PurchaseTime = saleEditContext?.SaleTime ?? DateTime.Now,
                SubmissionToken = GetOrCreatePurchaseSubmissionToken()
            };
            scannedProductsOverview.Products = GetScannedProducts();
            if (!preservePrices)
            {
                await ResetTemporaryScannedProductPricingAsync(scannedProductsOverview.Products);
            }
            await ApplyCustomerProductRabatsAsync(
                scannedProductsOverview.Products,
                scannedProductsOverview.FullName,
                replaceCurrentRabats: !preservePrices);
            HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProductsOverview.Products));
            ViewBag.HasLiveCartDisplay = PublishActiveLiveCartDisplay();
            ViewBag.IsAddingToExistingSale = saleEditContext != null;
            ViewBag.IsAddingToExistingReservation = saleEditContext?.IsReservation == true;
            ViewBag.BuyerNames = await GetDistinctSalesCustomerNamesAsync();

            if (TempData["SuccessMessage"] != null)
                ViewBag.SuccessMessage = TempData["SuccessMessage"].ToString();
            if (TempData["ErrorMessage"] != null)
                ViewBag.ErrorMessage = TempData["ErrorMessage"].ToString();

            return View(scannedProductsOverview);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateBuyer([FromForm] string? fullName)
        {
            var trimmedName = fullName?.Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                return BadRequest(new
                {
                    success = false,
                    message = GetLocalizedText("BuyerNameRequired", "Buyer name is required.")
                });
            }

            if (trimmedName.Length > 50)
            {
                return BadRequest(new
                {
                    success = false,
                    message = GetLocalizedText("BuyerNameTooLong", "Buyer name cannot be longer than 50 characters.")
                });
            }

            var normalizedName = trimmedName.ToUpperInvariant();
            var existingNames = await _context.Prodaje
                .AsNoTracking()
                .Select(sale => sale.CustomerFullName)
                .Concat(_context.Kupci.AsNoTracking().Select(buyer => buyer.CustomerFullName))
                .ToListAsync();

            if (existingNames.Any(name =>
                    string.Equals(name?.Trim(), normalizedName, StringComparison.OrdinalIgnoreCase)))
            {
                return Conflict(new
                {
                    success = false,
                    message = GetLocalizedText("BuyerNameAlreadyExists", "A buyer with this name already exists.")
                });
            }

            // A newly entered buyer belongs to the pending sale only. The buyer record is
            // created by the confirmed purchase transaction, together with the sale itself.
            return Json(new
            {
                success = true,
                fullName = normalizedName,
                message = GetLocalizedText(
                    "BuyerCreated",
                    "Buyer has been selected and will be created when the purchase is confirmed.")
            });
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> ScannedProductsToBePurchased(
            ScannedProductsOverviewViewModel spovm,
            string? confirmationMode = null)
        {
            try
            {
                if (!HasCurrentPurchaseSubmissionToken(spovm.SubmissionToken))
                {
                    TempData["ErrorMessage"] = "Ova kupovina je već obrađena ili je stranica zastarjela. Vratite se na skener i pokušajte ponovo.";
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                var saleEditContext = SaleEditSession.Get(HttpContext.Session);
                var isCreatingReservation = string.Equals(confirmationMode, "reservation", StringComparison.OrdinalIgnoreCase);
                var isReservationConversion = saleEditContext?.IsReservation == true;
                if (isCreatingReservation && saleEditContext != null)
                {
                    TempData["ErrorMessage"] = GetLocalizedText(
                        "ReservationAlreadyOpen",
                        "This reservation is already open. Confirm the purchase or return to the reservation details.");
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                // A reservation keeps its own timestamp while it is being edited. Once it is
                // confirmed as a sale, the sale must receive the actual confirmation time.
                var purchaseTime = isReservationConversion
                    ? DateTime.Now
                    : saleEditContext?.SaleTime ?? DateTime.Now;
                spovm.PurchaseTime = DateTime.ParseExact(purchaseTime.ToString("HH:mm:ss dd/MM/yyyy"), "HH:mm:ss dd/MM/yyyy", null);
                spovm.Products = GetScannedProducts();
                if (spovm.Products == null || !spovm.Products.Any())
                {
                    TempData["ErrorMessage"] = "Nema proizvoda za prodaju.";
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                if (string.IsNullOrWhiteSpace(saleEditContext?.CustomerFullName) && string.IsNullOrWhiteSpace(spovm.FullName))
                {
                    TempData["ErrorMessage"] = "Ime kupca je obavezno.";
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                if (spovm.Products.Any(product => !product.ExistingSaleId.HasValue && product.Quantity <= 0))
                {
                    TempData["ErrorMessage"] = "Količina svakog proizvoda mora biti veća od nule.";
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                if (spovm.Products.Any(product =>
                    !product.ExistingSaleId.HasValue &&
                    product.PoMjeri &&
                    (!product.Width.HasValue ||
                     !product.Length.HasValue ||
                     !product.ConsumedLengthPerUnit.HasValue ||
                     product.ConsumedLengthPerUnit.Value <= 0)))
                {
                    TempData["ErrorMessage"] = "Po mjeri proizvod nema ispravne dimenzije za prodaju.";
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                var sellerName = BuildSellerName();
                var customerFullName = saleEditContext?.CustomerFullName ?? TruncateValue(spovm.FullName.ToUpper().Trim(), 50);
                var plannedPaymentType = TruncateValue(
                    saleEditContext?.PlannedPaymentType ??
                    (string.IsNullOrWhiteSpace(spovm.PlannedPaymentType) ? "OSTALO" : spovm.PlannedPaymentType.Trim()),
                    20);
                // Employees cannot manually change rabats, so the selected buyer must always
                // determine the final discount instead of retaining a stale session value.
                await ApplyCustomerProductRabatsAsync(
                    spovm.Products,
                    customerFullName,
                    replaceCurrentRabats: User.IsInRole("employee"));

                var existingSaleLines = spovm.Products
                    .Where(product => product.ExistingSaleId.HasValue)
                    .ToList();
                var existingSaleIds = existingSaleLines
                    .Select(product => product.ExistingSaleId!.Value)
                    .Distinct()
                    .ToList();
                var sessionExistingSaleIds = saleEditContext?.ExistingSaleIds
                    .Distinct()
                    .ToList() ?? new List<int>();

                if (saleEditContext == null && existingSaleIds.Count > 0)
                {
                    TempData["ErrorMessage"] = GetLocalizedText(
                        "ExistingSaleSessionRequired",
                        "Unable to continue adding to the existing sale. Return to the sales report and try again.");
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                if (saleEditContext != null &&
                    (existingSaleIds.Count != existingSaleLines.Count ||
                     (!isReservationConversion &&
                      !existingSaleIds.OrderBy(id => id).SequenceEqual(sessionExistingSaleIds.OrderBy(id => id))) ||
                     (isReservationConversion &&
                       existingSaleIds.Any(id => !sessionExistingSaleIds.Contains(id)))))
                {
                    TempData["ErrorMessage"] = GetLocalizedText(
                        "ExistingSaleSessionChanged",
                        "The existing sale data changed. Return to the sales report and try again.");
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                // A reservation may deliberately have rows removed in the scanner. Load the
                // whole reservation session so those omitted rows can release their hold.
                var saleIdsToLoad = isReservationConversion
                    ? sessionExistingSaleIds
                    : existingSaleIds;
                var existingSalesById = saleIdsToLoad.Count == 0
                    ? new Dictionary<int, Prodaja>()
                    : await (isReservationConversion
                            ? _context.Prodaje.IgnoreQueryFilters()
                            : _context.Prodaje)
                        .Include(sale => sale.Tepih)
                            .ThenInclude(product => product.Dzaks)
                        .Include(sale => sale.DzakAllocations)
                        .Where(sale => saleIdsToLoad.Contains(sale.Id) && sale.IsReservation == isReservationConversion)
                        .ToDictionaryAsync(sale => sale.Id);

                if (saleEditContext != null &&
                    (existingSalesById.Count != saleIdsToLoad.Count ||
                     existingSalesById.Values.Any(sale =>
                         sale.Disabled ||
                         sale.IsReservation != isReservationConversion ||
                         sale.CustomerFullName != saleEditContext.CustomerFullName ||
                         (saleEditContext.IsGroupedByDay
                             ? !saleEditContext.SaleDate.HasValue ||
                               sale.VrijemeProdaje.Date != saleEditContext.SaleDate.Value.Date
                             : sale.VrijemeProdaje != saleEditContext.SaleTime))))
                {
                    TempData["ErrorMessage"] = GetLocalizedText(
                        "ExistingSaleUnavailable",
                        "The existing sale is no longer available for adding products.");
                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                }

                var removedDirectSaleProductIds = new List<int>();

                var requestedQuantities = spovm.Products
                    .Where(product => !product.ExistingSaleId.HasValue && !product.PoMjeri && !product.IsDzakSale)
                    .GroupBy(product => product.Id)
                    .ToDictionary(group => group.Key, group => group.Sum(product => product.Quantity));

                var dzakRequests = spovm.Products
                    .Where(product => !product.ExistingSaleId.HasValue && product.IsDzakSale)
                    .GroupBy(product => product.Id)
                    .ToDictionary(
                        group => group.Key,
                        group => group
                            .SelectMany(product => product.DzakAllocations ?? new List<DzakAllocationItemViewModel>())
                            .Where(item => item.SelectedAmount > 0)
                            .GroupBy(item => item.DzakId)
                            .ToDictionary(itemGroup => itemGroup.Key, itemGroup => itemGroup.Sum(item => item.SelectedAmount)));

                var poMjeriRequests = spovm.Products
                    .Where(product => !product.ExistingSaleId.HasValue && product.PoMjeri)
                    .GroupBy(product => product.Id)
                    .ToDictionary(
                        group => group.Key,
                        group => group.Sum(product => (product.ConsumedLengthPerUnit ?? 0) * product.Quantity));

                var productIds = requestedQuantities.Keys
                    .Union(dzakRequests.Keys)
                    .Union(poMjeriRequests.Keys)
                    .Distinct()
                    .ToList();
                var productsById = await _context.Tepisi
                    .Include(product => product.Dzaks)
                    .Where(product => productIds.Contains(product.Id))
                    .ToDictionaryAsync(product => product.Id);

                // A reservation claims a specific sack allocation, so later reservations and
                // direct sales cannot silently choose the same units from that sack.
                var requestedDzakIds = dzakRequests.Values
                    .SelectMany(request => request.Keys)
                    .Distinct()
                    .ToList();
                var reservedDzakAmountsById = requestedDzakIds.Count == 0
                    ? new Dictionary<int, int>()
                    : await _context.Prodaje
                        .IgnoreQueryFilters()
                        .Where(sale => sale.IsReservation && !sale.Disabled)
                        .SelectMany(sale => sale.DzakAllocations)
                        .Where(allocation => requestedDzakIds.Contains(allocation.SourceDzakId))
                        .GroupBy(allocation => allocation.SourceDzakId)
                        .ToDictionaryAsync(group => group.Key, group => group.Sum(allocation => allocation.Amount));

                if (isCreatingReservation)
                {
                    var reservationRequests = spovm.Products
                        .Where(product => !product.ExistingSaleId.HasValue)
                        .GroupBy(product => product.Id)
                        .ToDictionary(group => group.Key, group => group.Sum(product => product.Quantity));

                    foreach (var reservationRequest in reservationRequests)
                    {
                        if (!productsById.TryGetValue(reservationRequest.Key, out var product) || product.Disabled)
                        {
                            TempData["ErrorMessage"] = $"Proizvod sa ID {reservationRequest.Key} nije pronađen.";
                            return RedirectToAction(nameof(ScannedProductsToBePurchased));
                        }

                        if (reservationRequest.Value > CalculateAvailableQuantity(product))
                        {
                            TempData["ErrorMessage"] = BuildStockUnavailableMessage(product, reservationRequest.Value);
                            return RedirectToAction(nameof(ScannedProductsToBePurchased));
                        }
                    }
                }

                foreach (var requestedProduct in requestedQuantities)
                {
                    if (!productsById.TryGetValue(requestedProduct.Key, out var product) || product.Disabled)
                    {
                        TempData["ErrorMessage"] = $"Proizvod sa ID {requestedProduct.Key} nije pronađen.";
                        return RedirectToAction(nameof(ScannedProductsToBePurchased));
                    }

                    // Normal sales can still follow the application's existing negative-stock
                    // rules, except that stock explicitly held by a reservation is unavailable.
                    if (!isCreatingReservation &&
                        !isReservationConversion &&
                        product.ReservedQuantity > 0 &&
                        requestedProduct.Value > CalculateAvailableQuantity(product))
                    {
                        TempData["ErrorMessage"] = BuildStockUnavailableMessage(product, requestedProduct.Value);
                        return RedirectToAction(nameof(ScannedProductsToBePurchased));
                    }

                    // Regular and per-m2 products may be sold even if the resulting quantity drops below zero.
                    // Po mjeri products keep their dedicated remaining-length validation below.
                }

                foreach (var poMjeriRequest in poMjeriRequests)
                {
                    if (!productsById.TryGetValue(poMjeriRequest.Key, out var product) || product.Disabled)
                    {
                        TempData["ErrorMessage"] = $"Proizvod sa ID {poMjeriRequest.Key} nije pronađen.";
                        return RedirectToAction(nameof(ScannedProductsToBePurchased));
                    }

                    if (product.CreatedForDirectSale)
                    {
                        continue;
                    }

                    var remainingLength = await GetRemainingPoMjeriLengthAsync(product);
                    if (poMjeriRequest.Value > remainingLength)
                    {
                        TempData["ErrorMessage"] = $"Nema dovoljno preostale dužine za proizvod {product.Name} ({product.ProductNumber}). Dostupno: {remainingLength} cm.";
                        return RedirectToAction(nameof(ScannedProductsToBePurchased));
                    }
                }

                foreach (var dzakRequest in dzakRequests)
                {
                    if (!productsById.TryGetValue(dzakRequest.Key, out var product) || product.Disabled)
                    {
                        TempData["ErrorMessage"] = $"Proizvod sa ID {dzakRequest.Key} nije pronađen.";
                        return RedirectToAction(nameof(ScannedProductsToBePurchased));
                    }

                    foreach (var allocation in dzakRequest.Value)
                    {
                        var dzak = product.Dzaks.FirstOrDefault(item => item.Id == allocation.Key);
                        if (dzak == null)
                        {
                            TempData["ErrorMessage"] = GetLocalizedText("SelectedSackWasNotFound", "One of the selected sacks was not found.");
                            return RedirectToAction(nameof(ScannedProductsToBePurchased));
                        }

                        var reservedFromThisSack = reservedDzakAmountsById.GetValueOrDefault(dzak.Id);
                        // A Dzak row is rebuilt after a partial depletion, which changes its ID.
                        // Lock an allocated row until its reservation is resolved so that the
                        // stored reservation continues to point at the correct source sack.
                        var availableUnits = reservedFromThisSack > 0
                            ? 0
                            : DzakHelper.CalculateUnits(dzak);
                        if (allocation.Value > availableUnits)
                        {
                            TempData["ErrorMessage"] = string.Format(
                                CultureInfo.CurrentCulture,
                                GetLocalizedText("SackSelectionExceedsAvailableAmount", "Selected sack amount exceeds the available amount ({0})."),
                                availableUnits);
                            return RedirectToAction(nameof(ScannedProductsToBePurchased));
                        }
                    }
                }

                var originalExistingSaleQuantities = existingSalesById
                    .ToDictionary(pair => pair.Key, pair => pair.Value.Quantity);

                foreach (var scannedProduct in spovm.Products)
                {
                    if (scannedProduct.ExistingSaleId.HasValue)
                    {
                        var existingSale = existingSalesById[scannedProduct.ExistingSaleId.Value];
                        var existingProduct = existingSale.Tepih;

                        if (isReservationConversion)
                        {
                            if (scannedProduct.Quantity < 0)
                            {
                                TempData["ErrorMessage"] = Inventar.Resources.Resource.InvalidQuantity;
                                return RedirectToAction(nameof(ScannedProductsToBePurchased));
                            }

                            if (existingSale.DzakAllocations.Count > 0 && scannedProduct.Quantity != existingSale.Quantity)
                            {
                                TempData["ErrorMessage"] = Inventar.Resources.Resource.ResourceManager.GetString("FixedQuantityForSackSale") ??
                                    "Quantity for the sack reservation is fixed.";
                                return RedirectToAction(nameof(ScannedProductsToBePurchased));
                            }

                            if (!existingProduct.PoMjeri &&
                                !existingProduct.CreatedForDirectSale &&
                                existingSale.DzakAllocations.Count == 0)
                            {
                                var reservedByOtherReservations = Math.Max(
                                    existingProduct.ReservedQuantity - existingSale.Quantity,
                                    0);
                                var availableAfterReleasingThisReservation = Math.Max(
                                    DzakHelper.CalculateEffectiveQuantity(existingProduct.Quantity, existingProduct.Dzaks) -
                                    reservedByOtherReservations,
                                    0);
                                if (scannedProduct.Quantity > availableAfterReleasingThisReservation)
                                {
                                    TempData["ErrorMessage"] = BuildStockUnavailableMessage(
                                        existingProduct,
                                        scannedProduct.Quantity,
                                        availableAfterReleasingThisReservation);
                                    return RedirectToAction(nameof(ScannedProductsToBePurchased));
                                }
                            }

                            existingProduct.ReservedQuantity = Math.Max(
                                existingProduct.ReservedQuantity - existingSale.Quantity,
                                0);

                            if (scannedProduct.Quantity == 0)
                            {
                                _context.Prodaje.Remove(existingSale);
                                continue;
                            }

                            if (!existingProduct.PoMjeri && !existingProduct.CreatedForDirectSale)
                            {
                                if (existingSale.DzakAllocations.Count > 0)
                                {
                                    ApplyDzakDepletion(
                                        existingProduct,
                                        existingSale.DzakAllocations
                                            .GroupBy(allocation => allocation.SourceDzakId)
                                            .ToDictionary(group => group.Key, group => group.Sum(allocation => allocation.Amount)));
                                }
                                else
                                {
                                    existingProduct.Quantity -= scannedProduct.Quantity;
                                }
                            }

                            existingSale.Quantity = scannedProduct.Quantity;
                            existingSale.Price = scannedProduct.Price;
                            existingSale.Rabat = scannedProduct.Rabat;
                            existingSale.VrijemeProdaje = spovm.PurchaseTime;
                            existingSale.IsReservation = false;
                            if (scannedProduct.IsDirectSaleProduct)
                            {
                                existingSale.DirectSaleOriginalTotal = scannedProduct.DirectSaleOriginalTotal;
                            }

                            continue;
                        }

                        // Dzak and temporary sales need their dedicated allocation workflows.
                        // Subtraction mode only changes existing ordinary sales.
                        if (((existingProduct.CreatedForDirectSale && !existingProduct.IsLaterProduct) || existingSale.DzakAllocations.Count > 0) &&
                            scannedProduct.Quantity != existingSale.Quantity)
                        {
                            TempData["ErrorMessage"] = existingSale.DzakAllocations.Count > 0
                                ? Inventar.Resources.Resource.ResourceManager.GetString("FixedQuantityForSackSale") ??
                                    "Quantity for the sack sale is fixed."
                                : Inventar.Resources.Resource.ResourceManager.GetString("FixedQuantityForDirectSaleProduct") ??
                                    "Quantity for the direct-sale product is fixed.";
                            return RedirectToAction(nameof(ScannedProductsToBePurchased));
                        }

                        if (scannedProduct.Quantity < 0)
                        {
                            TempData["ErrorMessage"] = Inventar.Resources.Resource.InvalidQuantity;
                            return RedirectToAction(nameof(ScannedProductsToBePurchased));
                        }

                        var quantityDifference = existingSale.Quantity - scannedProduct.Quantity;

                        if (!existingProduct.PoMjeri &&
                            !existingProduct.CreatedForDirectSale &&
                            existingSale.DzakAllocations.Count == 0 &&
                            quantityDifference != 0)
                        {
                            // Reducing a previous ordinary sale returns that quantity to inventory.
                            existingProduct.Quantity += quantityDifference;
                        }

                        if (scannedProduct.Quantity == 0)
                        {
                            _context.Prodaje.Remove(existingSale);
                            continue;
                        }

                        existingSale.Quantity = scannedProduct.Quantity;
                        existingSale.Price = scannedProduct.Price;
                        existingSale.Rabat = scannedProduct.Rabat;
                        if (scannedProduct.IsDirectSaleProduct)
                        {
                            existingSale.DirectSaleOriginalTotal = scannedProduct.DirectSaleOriginalTotal;
                        }

                        continue;
                    }

                    var sale = new Prodaja
                    {
                        TepihId = scannedProduct.Id,
                        Quantity = scannedProduct.Quantity,
                        CustomerFullName = customerFullName,
                        VrijemeProdaje = spovm.PurchaseTime,
                        Price = scannedProduct.Price,
                        Rabat = scannedProduct.Rabat,
                        CustomWidth = scannedProduct.PoMjeri ? scannedProduct.Width : null,
                        CustomLength = scannedProduct.PoMjeri ? scannedProduct.Length : null,
                        ConsumedLength = scannedProduct.PoMjeri ? scannedProduct.ConsumedLengthPerUnit : null,
                        DirectSaleOriginalTotal = scannedProduct.IsDirectSaleProduct ? scannedProduct.DirectSaleOriginalTotal : null,
                        PlannedPaymentType = plannedPaymentType,
                        Prodavac = TruncateValue(sellerName, 50),
                        Disabled = false,
                        IsReservation = isCreatingReservation,
                        // New lines added through a completed grouped sale stay in that same block.
                        DailySalesCompletionId = isCreatingReservation
                            ? null
                            : saleEditContext?.DailySalesCompletionId
                    };

                    if (scannedProduct.IsDzakSale)
                    {
                        var product = productsById[scannedProduct.Id];
                        var selectedAllocations = NormalizeDzakAllocationSelections(scannedProduct.DzakAllocations);

                        sale.Quantity = 0;
                        foreach (var allocation in selectedAllocations)
                        {
                            var sourceDzak = product.Dzaks.First(item => item.Id == allocation.DzakId);
                            var amount = allocation.SelectedAmount;

                            sale.DzakAllocations.Add(new ProdajaDzakAllocation
                            {
                                SourceDzakId = sourceDzak.Id,
                                Amount = amount,
                                SackCapacity = sourceDzak.SackCapacity > 0 ? sourceDzak.SackCapacity : sourceDzak.Quantity,
                                Warehouse = sourceDzak.Warehouse
                            });
                            sale.Quantity += amount;
                        }

                        if (sale.Quantity == 0)
                        {
                            throw new InvalidOperationException("A sack sale must include at least one selected sack amount.");
                        }
                    }

                    _context.Prodaje.Add(sale);
                }

                if (isReservationConversion)
                {
                    var retainedSaleIds = existingSaleIds.ToHashSet();
                    foreach (var removedReservation in existingSalesById.Values
                                 .Where(sale => !retainedSaleIds.Contains(sale.Id)))
                    {
                        removedReservation.Tepih.ReservedQuantity = Math.Max(
                            removedReservation.Tepih.ReservedQuantity - removedReservation.Quantity,
                            0);
                        if (removedReservation.Tepih.CreatedForDirectSale)
                        {
                            removedDirectSaleProductIds.Add(removedReservation.TepihId);
                        }
                        _context.Prodaje.Remove(removedReservation);
                    }
                }

                if (isCreatingReservation)
                {
                    foreach (var reservationProduct in spovm.Products.Where(product => !product.ExistingSaleId.HasValue))
                    {
                        productsById[reservationProduct.Id].ReservedQuantity += reservationProduct.Quantity;
                    }
                }
                else
                {
                    foreach (var requestedProduct in requestedQuantities)
                    {
                        productsById[requestedProduct.Key].Quantity -= requestedProduct.Value;
                    }

                    foreach (var dzakRequest in dzakRequests)
                    {
                        ApplyDzakDepletion(productsById[dzakRequest.Key], dzakRequest.Value);
                    }
                }

                var customerExists = await _context.Kupci
                    .AnyAsync(customer => customer.CustomerFullName == customerFullName);

                if (!customerExists && !isCreatingReservation)
                {
                    _context.Kupci.Add(new Kupac
                    {
                        CustomerFullName = customerFullName
                    });
                }

                var isEmployeeOnly = User.IsInRole("employee") &&
                    !User.IsInRole("admin") &&
                    !User.IsInRole("superadmin");
                if (isEmployeeOnly && isReservationConversion)
                {
                    _context.AdminNotifications.Add(new AdminNotification
                    {
                        NotificationKey = $"employee-reservation-moved:{Guid.NewGuid():N}",
                        Type = AdminNotificationTypes.EmployeeReservationMovedToSales,
                        ProdajaId = existingSaleIds.FirstOrDefault() > 0
                            ? existingSaleIds.First()
                            : null,
                        CustomerFullName = customerFullName,
                        SaleTime = spovm.PurchaseTime,
                        ActorFullName = sellerName,
                        CreatedUtc = DateTime.UtcNow
                    });
                }
                if (isEmployeeOnly && saleEditContext != null && !isReservationConversion && !isCreatingReservation)
                {
                    var changedProductDescriptions = spovm.Products
                        .Select(product =>
                        {
                            var productLabel = string.IsNullOrWhiteSpace(product.ProductNumber)
                                ? product.Name
                                : $"{product.Name} ({product.ProductNumber})";

                            if (product.ExistingSaleId.HasValue &&
                                originalExistingSaleQuantities.TryGetValue(product.ExistingSaleId.Value, out var originalQuantity))
                            {
                                return originalQuantity == product.Quantity
                                    ? null
                                    : $"{productLabel}: {originalQuantity} -> {product.Quantity}";
                            }

                            return $"{productLabel}: +{product.Quantity}";
                        })
                        .Where(description => !string.IsNullOrWhiteSpace(description))
                        .ToList();

                    if (changedProductDescriptions.Count > 0)
                    {
                        _context.AdminNotifications.Add(new AdminNotification
                        {
                            NotificationKey = $"employee-sale-added-to-group:{Guid.NewGuid():N}",
                            Type = AdminNotificationTypes.EmployeeSaleAddedToExistingGroup,
                            CustomerFullName = customerFullName,
                            SaleTime = spovm.PurchaseTime,
                            ActorFullName = sellerName,
                            Details = TruncateValue(string.Join("; ", changedProductDescriptions), 500),
                            CreatedUtc = DateTime.UtcNow
                        });
                    }
                }

                _context.PurchaseSubmissions.Add(new PurchaseSubmission
                {
                    Token = spovm.SubmissionToken!.Trim(),
                    CreatedUtc = DateTime.UtcNow,
                    IsReservation = isCreatingReservation
                });

                // A single SaveChanges call already runs in an EF-managed transaction.
                await _context.SaveChangesAsync();

                // The cart was finalized as a sale or reservation, so free the paired TV now.
                EndActiveLiveCartDisplay();

                // Clean up temporary products only after their reservation rows are gone.
                if (removedDirectSaleProductIds.Count > 0)
                {
                    await DeleteDirectSaleProductsIfUnusedAsync(removedDirectSaleProductIds, spovm.Products);
                }

                _sessionService.ClearScannedProducts(HttpContext.Session);
                SaleEditSession.Clear(HttpContext.Session);
                HttpContext.Session.Remove(PurchaseSubmissionTokenSessionKey);

                if (spovm.PrintPDF && !isCreatingReservation)
                {
                    try
                    {
                        var pdfBytes = GeneratePurchasePdf(spovm, sellerName);
                        return File(pdfBytes, "application/pdf", "OrderDetails.pdf");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "PDF generation failed for purchase.");
                        TempData["SuccessMessage"] = "Uspješna prodaja";
                        TempData["ErrorMessage"] = "Prodaja je evidentirana, ali PDF nije mogao biti generisan.";
                        return RedirectToAction(nameof(ScannedProductsToBePurchased));
                    }
                }

                TempData["SuccessMessage"] = isCreatingReservation
                    ? GetLocalizedText("ReservationCreated", "Reservation created successfully.")
                    : "Uspješna prodaja";
                if (isReservationConversion)
                {
                    TempData["SaleAddedToExistingGroup"] = GetLocalizedText(
                        "ReservationMovedToSales",
                        "Reservation was moved to sales successfully.");
                    return RedirectToAction("Details", "Sales", new
                    {
                        customer = customerFullName,
                        saleTime = spovm.PurchaseTime,
                        groupByDay = false
                    });
                }

                if (!string.IsNullOrWhiteSpace(saleEditContext?.ReturnToDetailsUrl))
                {
                    TempData["SaleAddedToExistingGroup"] = GetLocalizedText(
                        "SaleAddedToExistingGroup",
                        "The sale was added to the existing sales group successfully.");
                    return Redirect(saleEditContext.ReturnToDetailsUrl);
                }

                return RedirectToAction(nameof(ScannedProductsToBePurchased));
            }
            catch (DbUpdateConcurrencyException ex)
            {
                _logger.LogWarning(ex, "Purchase process hit a concurrency conflict.");
                TempData["ErrorMessage"] = "Zaliha se promijenila tokom prodaje. Osvježite podatke i pokušajte ponovo.";
                return RedirectToAction(nameof(ScannedProductsToBePurchased));
            }
            catch (DbUpdateException ex) when (IsDuplicatePurchaseSubmission(ex))
            {
                _logger.LogWarning(ex, "Duplicate purchase confirmation was prevented.");
                _sessionService.ClearScannedProducts(HttpContext.Session);
                SaleEditSession.Clear(HttpContext.Session);
                HttpContext.Session.Remove(PurchaseSubmissionTokenSessionKey);
                EndActiveLiveCartDisplay();
                TempData["SuccessMessage"] = "Kupovina je već potvrđena.";
                return RedirectToAction(nameof(ScannedProductsToBePurchased));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during purchase process.");
                return StatusCode(500, "Dogodila se greška prilikom obrade kupovine.");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> AddDzaks(int id, List<DzakFormRowViewModel>? dzakRows)
        {
            if (!TryValidateDzakRows(dzakRows, out var normalizedRows, out var errorMessage))
            {
                TempData["InventoryGalleryErrorMessage"] = errorMessage;
                return RedirectToAction(nameof(Edit), new { id });
            }

            if (normalizedRows.Count == 0)
            {
                TempData["InventoryGalleryErrorMessage"] = GetLocalizedText("NoSacksAdded", "No sacks were added.");
                return RedirectToAction(nameof(Edit), new { id });
            }

            var product = await _context.Tepisi
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == id && !item.Disabled);

            if (product == null)
            {
                return NotFound("Product not found.");
            }

            if (product.PoMjeri)
            {
                TempData["InventoryGalleryErrorMessage"] = GetLocalizedText("SacksNotSupportedForPerMeasureProducts", "Sacks are currently not supported for per-measure products.");
                return RedirectToAction(nameof(Edit), new { id });
            }

            await AddDzaksAsync(id, normalizedRows);
            TempData["InventoryGallerySuccessMessage"] = string.Format(
                CultureInfo.CurrentCulture,
                GetLocalizedText("SacksAddedMessage", "Added sacks: {0}."),
                normalizedRows.Count);
            return RedirectToAction(nameof(Edit), new { id });
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> Dzak()
        {
            var products = await _context.Tepisi
                .Include(product => product.Dzaks)
                .AsNoTracking()
                .Where(product => !product.Disabled && product.Dzaks.Any(dzak => dzak.Sacks > 0 && dzak.Quantity > 0))
                .OrderBy(product => product.Name)
                .ThenBy(product => product.Model)
                .ThenBy(product => product.Color)
                .ToListAsync();

            TextEncodingHelper.DecodeProductsForDisplay(products);

            var model = new DzakProductListViewModel
            {
                Products = products
                    .Select(product =>
                    {
                        var dzaks = product.Dzaks
                            .Where(item => item.Sacks > 0 && item.Quantity > 0)
                            .ToList();

                        return new DzakProductListItemViewModel
                        {
                            ProductId = product.Id,
                            ProductNumber = product.ProductNumber ?? string.Empty,
                            Name = product.Name ?? string.Empty,
                            Model = product.Model ?? string.Empty,
                            Color = product.Color ?? string.Empty,
                            Size = PoMjeriHelper.FormatSize(product.Width, product.Length),
                            BaseQuantity = product.Quantity,
                            DzakQuantity = DzakHelper.CalculateUnits(dzaks),
                            EffectiveQuantity = DzakHelper.CalculateEffectiveQuantity(product.Quantity, dzaks),
                            TotalSacks = DzakHelper.CalculateTotalSacks(dzaks)
                        };
                    })
                    .ToList()
            };

            return View(model);
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> DzakDetails(int id)
        {
            var product = await _context.Tepisi
                .Include(item => item.Dzaks)
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == id && !item.Disabled);

            if (product == null)
            {
                return NotFound();
            }

            TextEncodingHelper.DecodeProductForDisplay(product);

            var dzaks = product.Dzaks
                .Where(item => item.Sacks > 0 && item.Quantity > 0)
                .OrderByDescending(item => item.Quantity)
                .ThenByDescending(item => item.Sacks)
                .ToList();

            var model = new DzakProductDetailsViewModel
            {
                ProductId = product.Id,
                ProductNumber = product.ProductNumber ?? string.Empty,
                Name = product.Name ?? string.Empty,
                Model = product.Model ?? string.Empty,
                Color = product.Color ?? string.Empty,
                BaseQuantity = product.Quantity,
                DzakQuantity = DzakHelper.CalculateUnits(dzaks),
                EffectiveQuantity = DzakHelper.CalculateEffectiveQuantity(product.Quantity, dzaks),
                Items = dzaks.Select(item => new DzakInstanceListItemViewModel
                {
                    Id = item.Id,
                    Sacks = item.Sacks,
                    Quantity = item.Quantity,
                    Warehouse = item.Warehouse
                }).ToList()
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> UpdateDzak(int id, int dzakId, int sacks, int quantity, string? warehouse)
        {
            if (sacks <= 0 || quantity <= 0)
            {
                TempData["InventoryGalleryErrorMessage"] = GetLocalizedText("SackRowPositiveValues", "Sack values must be greater than zero.");
                return RedirectToAction(nameof(DzakDetails), new { id });
            }

            if (!TryNormalizeDzakWarehouse(warehouse, out var normalizedWarehouse))
            {
                TempData["InventoryGalleryErrorMessage"] = GetLocalizedText("InvalidWarehouse", "Warehouse must be Kašmir or Nagrada.");
                return RedirectToAction(nameof(DzakDetails), new { id });
            }

            var product = await _context.Tepisi
                .Include(item => item.Dzaks)
                .FirstOrDefaultAsync(item => item.Id == id && !item.Disabled);

            if (product == null)
            {
                return NotFound();
            }

            var dzak = product.Dzaks.FirstOrDefault(item => item.Id == dzakId);
            if (dzak == null)
            {
                return NotFound();
            }

            dzak.Sacks = sacks;
            dzak.Quantity = quantity;
            dzak.SackCapacity = quantity;
            dzak.Warehouse = normalizedWarehouse;
            NormalizeTrackedDzaksForProduct(product);
            await _context.SaveChangesAsync();

            TempData["InventoryGallerySuccessMessage"] = GetLocalizedText("SackUpdatedMessage", "Sack was updated successfully.");
            return RedirectToAction(nameof(DzakDetails), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> DeleteDzak(int id, int dzakId)
        {
            var dzak = await _context.Dzaks.FirstOrDefaultAsync(item => item.Id == dzakId && item.TepihId == id);
            if (dzak == null)
            {
                return NotFound();
            }

            _context.Dzaks.Remove(dzak);
            await _context.SaveChangesAsync();

            TempData["InventoryGallerySuccessMessage"] = GetLocalizedText("SackDeletedMessage", "Sack was deleted successfully.");
            return RedirectToAction(nameof(DzakDetails), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> EmptyDzak(int id, int dzakId, int amountToEmpty)
        {
            if (amountToEmpty <= 0)
            {
                TempData["InventoryGalleryErrorMessage"] = GetLocalizedText("EnterPositiveAmountToEmpty", "Enter an amount greater than zero.");
                return RedirectToAction(nameof(DzakDetails), new { id });
            }

            var product = await _context.Tepisi
                .Include(item => item.Dzaks)
                .FirstOrDefaultAsync(item => item.Id == id && !item.Disabled);

            if (product == null)
            {
                return NotFound();
            }

            var dzak = product.Dzaks.FirstOrDefault(item => item.Id == dzakId);
            if (dzak == null)
            {
                return NotFound();
            }

            var dzakBeforeEmptying = new Dzak
            {
                Id = dzak.Id,
                TepihId = dzak.TepihId,
                Sacks = dzak.Sacks,
                Quantity = dzak.Quantity,
                SackCapacity = dzak.SackCapacity,
                Warehouse = dzak.Warehouse
            };
            var productQuantityBeforeEmptying = product.Quantity;
            var totalAmount = DzakHelper.CalculateUnits(dzak);
            if (amountToEmpty > totalAmount)
            {
                TempData["InventoryGalleryErrorMessage"] = string.Format(
                    CultureInfo.CurrentCulture,
                    GetLocalizedText("SackSelectionExceedsAvailableAmount", "Selected sack amount exceeds the available amount ({0})."),
                    totalAmount);
                return RedirectToAction(nameof(DzakDetails), new { id });
            }

            product.Quantity += amountToEmpty;
            ApplyDzakDepletion(product, new Dictionary<int, int> { [dzakId] = amountToEmpty });
            await _context.SaveChangesAsync();
            _businessAuditLogger.LogDzakChanged(
                dzakBeforeEmptying,
                [
                    new BusinessAuditChange("Amount transferred to product", 0, amountToEmpty),
                    new BusinessAuditChange("Product Quantity", productQuantityBeforeEmptying, product.Quantity)
                ],
                "Dzak emptied");

            TempData["InventoryGallerySuccessMessage"] = GetLocalizedText("SackEmptiedMessage", "Selected amount was transferred to the product quantity.");
            return RedirectToAction(nameof(DzakDetails), new { id });
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult ExportScannedProductsToPdf([FromBody] ScannedProductsOverviewViewModel spovm)
        {
            if (spovm?.Products == null || !spovm.Products.Any())
            {
                return BadRequest(GetLocalizedText("NoProductsToExport", "No products to export."));
            }

            try
            {
                spovm.FullName ??= string.Empty;
                if (spovm.PurchaseTime == default)
                {
                    spovm.PurchaseTime = DateTime.Now;
                }

                var sellerName = BuildSellerName();
                var pdfBytes = GeneratePurchasePdf(spovm, sellerName);

                var customerFullName = spovm.FullName.ToUpperInvariant().Trim();
                foreach (var invalidChar in System.IO.Path.GetInvalidFileNameChars())
                {
                    customerFullName = customerFullName.Replace(invalidChar, '-');
                }

                var fileName = $"{spovm.PurchaseTime:dd-MM-yyyy HH.mm} {customerFullName}.pdf".Trim();
                return File(pdfBytes, "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to export scanned products to PDF before purchase confirmation.");
                return StatusCode(500, GetLocalizedText("ErrorExportingPdf", "An error occurred while exporting PDF."));
            }
        }

        private byte[] GeneratePurchasePdf(ScannedProductsOverviewViewModel spovm, string userFullName)
        {
            try
            {
                using var stream = new MemoryStream();
                var writer = new PdfWriter(stream);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A5);
                document.SetMargins(20, 10, 20, 10);
                document.SetFontSize(7);

                // Load font with error check
                string fontPath = System.IO.Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font file missing at {Path}", fontPath);
                    throw new Exception("Font path doesn't exist!");
                    //return StatusCode(500, "Font file not found.");
                }

                PdfFont font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                var headerTable = new Table(3)
                    .UseAllAvailableWidth()
                    .SetMarginBottom(5);

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph($"{@Inventar.Resources.Resource.Seller}: {userFullName}"))
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.LEFT));

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph($"{spovm.FullName.ToUpper().Trim()}").SetFontSize(10).SimulateBold())
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.CENTER));

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph($"{@Inventar.Resources.Resource.Time}: {spovm.PurchaseTime:dd/MM/yyyy HH:mm:ss}"))
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.RIGHT));

                document.Add(headerTable);
                document.Add(new Paragraph("\n"));

                decimal? totalPrice = 0;
                decimal? totalM2 = 0;
                int totalQuantity = 0;

                var table = new Table(8).UseAllAvailableWidth();

                if (User.Identity.IsAuthenticated && (User.IsInRole("admin") || User.IsInRole("superadmin")))
                {
                    string[] headers = { @Inventar.Resources.Resource.ProductNumber, @Inventar.Resources.Resource.Name, @Inventar.Resources.Resource.Price, @Inventar.Resources.Resource.Size, @Inventar.Resources.Resource.Quantity, "m²", @Inventar.Resources.Resource.M2Total, @Inventar.Resources.Resource.Amount };

                    foreach (var header in headers)
                    {
                        table.AddHeaderCell(new Cell()
                            .Add(new iText.Layout.Element.Paragraph(header))
                            .SetTextAlignment(TextAlignment.CENTER)
                            .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                            .SimulateBold()
                            .SetBackgroundColor(iText.Kernel.Colors.ColorConstants.LIGHT_GRAY)
                            .SetPadding(1)
                            .SetHeight(10));
                    }

                    var groupedProducts = from p in spovm.Products
                                          group p by new
                                          {
                                              p.Name,
                                              p.Length,
                                              p.Width,
                                              p.M2PerUnit,
                                              p.ProductNumber,
                                              p.Price,
                                              Rabat = p.Rabat ?? 0,
                                              p.PerM2,
                                              p.PoMjeri,
                                              p.IsDzakSale
                                          } into g
                                          select new ReceiptViewModel
                                          {
                                              ProductNumber = g.Key.ProductNumber,
                                              Name = g.Key.Name,
                                              Price = g.Key.Price * (1m - g.Key.Rabat / 100m),
                                              Size = $"{g.Key.Width}X{g.Key.Length}",
                                              M2PerUnit = g.Key.M2PerUnit,
                                              M2Total = g.Sum(p => p.M2Total),
                                              Quantity = g.Sum(p => p.Quantity),
                                              PriceTotal = g.Sum(p => p.PriceTotal),
                                              IsDzakSale = g.Key.IsDzakSale
                                          };

                    foreach (var item in groupedProducts)
                    {
                        var rowBackgroundColor = item.IsDzakSale ? DzakRowHighlightHex : null;
                        table.AddCell(CreateCenteredCell(item.ProductNumber, rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(item.Name, rowBackgroundColor));
                        table.AddCell(CreateCenteredCell($"{DecimalPrecision.Format(item.Price)}€", rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(item.Size, rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(item.Quantity.ToString(), rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(DecimalPrecision.FormatOrEmpty(item.M2PerUnit), rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(DecimalPrecision.FormatOrEmpty(item.M2Total), rowBackgroundColor));
                        table.AddCell(CreateCenteredCell($"{DecimalPrecision.Format(item.PriceTotal)}€", rowBackgroundColor));

                        totalPrice += item.PriceTotal;
                        totalM2 += item.M2Total;
                        totalQuantity += item.Quantity;
                    }

                    // Totals row
                    table.AddCell(CreateCenteredBoldCell(""));
                    table.AddCell(CreateCenteredBoldCell(""));
                    table.AddCell(CreateCenteredBoldCell(""));
                    table.AddCell(CreateCenteredBoldCell(@Inventar.Resources.Resource.Total + ":").SetFontSize(9));
                    table.AddCell(CreateCenteredBoldCell(totalQuantity.ToString()).SetFontSize(9));
                    table.AddCell(CreateCenteredBoldCell(""));
                    table.AddCell(CreateCenteredBoldCell(DecimalPrecision.Format(totalM2 ?? 0m)).SetFontSize(9));
                    table.AddCell(CreateCenteredBoldCell($"{DecimalPrecision.Format(totalPrice ?? 0m)}€").SetFontSize(9));
                }
                else
                {
                    table = new Table(5).UseAllAvailableWidth();
                    string[] headers = { @Inventar.Resources.Resource.Name, @Inventar.Resources.Resource.Size, @Inventar.Resources.Resource.Quantity, "m²", @Inventar.Resources.Resource.M2Total};

                    foreach (var header in headers)
                    {
                        table.AddHeaderCell(new Cell()
                            .Add(new iText.Layout.Element.Paragraph(header))
                            .SetTextAlignment(TextAlignment.CENTER)
                            .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                            .SimulateBold()
                            .SetBackgroundColor(iText.Kernel.Colors.ColorConstants.LIGHT_GRAY)
                            .SetPadding(1)
                            .SetHeight(10));
                    }

                    var groupedProducts = from p in spovm.Products
                                          group p by new { p.Name, p.Length, p.Width, p.M2PerUnit, p.ProductNumber, p.Price, p.IsDzakSale } into g
                                          select new ReceiptViewModel
                                          {
                                              ProductNumber = g.Key.ProductNumber,
                                              Name = g.Key.Name,
                                              Price = g.Average(p => p.Price),
                                              Size = $"{g.Key.Width}X{g.Key.Length}",
                                              M2PerUnit = g.Key.M2PerUnit,
                                              M2Total = g.Sum(p => p.M2Total),
                                              Quantity = g.Sum(p => p.Quantity),
                                              PriceTotal = g.Sum(p => p.PriceTotal),
                                              IsDzakSale = g.Key.IsDzakSale
                                          };

                    foreach (var item in groupedProducts)
                    {
                        var rowBackgroundColor = item.IsDzakSale ? DzakRowHighlightHex : null;
                        table.AddCell(CreateCenteredCell(item.Name, rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(item.Size, rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(item.Quantity.ToString(), rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(DecimalPrecision.FormatOrEmpty(item.M2PerUnit), rowBackgroundColor));
                        table.AddCell(CreateCenteredCell(DecimalPrecision.FormatOrEmpty(item.M2Total), rowBackgroundColor));

                        totalPrice += item.PriceTotal;
                        totalM2 += item.M2Total;
                        totalQuantity += item.Quantity;
                    }

                    // Totals row
                    table.AddCell(CreateCenteredBoldCell(""));
                    table.AddCell(CreateCenteredBoldCell(@Inventar.Resources.Resource.Total + ":"));
                    table.AddCell(CreateCenteredBoldCell(totalQuantity.ToString()));
                    table.AddCell(CreateCenteredBoldCell(""));
                    table.AddCell(CreateCenteredBoldCell(DecimalPrecision.Format(totalM2 ?? 0m)));
                }

                document.Add(table);
                document.Close();
                return stream.ToArray();
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "PDF generation failed for purchase: {Customer}", spovm.FullName);
                throw;
            }

        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> DeleteScannedProduct(string lineId)
        {
            try
            {
                var scannedProds = GetScannedProducts();

                var item = scannedProds.FirstOrDefault(i => i.LineId == lineId);
                if (item != null)
                {
                    var isEditingReservation = SaleEditSession.Get(HttpContext.Session)?.IsReservation == true;
                    if (item.ExistingSaleId.HasValue && !isEditingReservation)
                    {
                        return RedirectToAction(nameof(QRCodeScanning));
                    }

                    scannedProds.Remove(item);
                    if (item.IsNonInventoryDirectSaleProduct)
                    {
                        await DeleteDirectSaleProductsIfUnusedAsync(new[] { item.Id }, scannedProds);
                    }
                    HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProds));
                }

                return RedirectToAction(nameof(QRCodeScanning));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while deleting scanned product line {LineId}", lineId);
                return StatusCode(500, "An error occurred while removing the product.");
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> UpdateQuantity(string lineId, string action, int? quantity, bool subtractionMode = false)
        {
            try
            {
                var saleEditContext = SaleEditSession.Get(HttpContext.Session);
                var scannedProds = GetScannedProducts();
                var item = scannedProds.FirstOrDefault(i => i.LineId == lineId);

                if (item == null)
                {
                    _logger.LogWarning("UpdateQuantity: No scanned product found with line ID {LineId}", lineId);
                    return NotFound(Inventar.Resources.Resource.ProductNotFound);
                }

                if (item.IsDirectSaleProduct)
                {
                    return Json(new
                    {
                        qty = item.Quantity,
                        m2Total = item.M2Total,
                        priceTotal = item.PriceTotal,
                        message = Inventar.Resources.Resource.FixedQuantityForDirectSaleProduct
                    });
                }

                if (item.IsDzakSale)
                {
                    return Json(new
                    {
                        qty = item.Quantity,
                        m2Total = item.M2Total,
                        priceTotal = item.PriceTotal,
                        message = "Kolicina za dzak prodaju se mijenja kroz dzak formu."
                    });
                }

                if (item.ExistingSaleId.HasValue)
                {
                    if (quantity.HasValue &&
                        (subtractionMode || saleEditContext?.IsReservation == true))
                    {
                        var existingSaleQuery = saleEditContext?.IsReservation == true
                            ? _context.Prodaje.IgnoreQueryFilters()
                            : _context.Prodaje;
                        var existingSale = await existingSaleQuery
                            .Include(sale => sale.Tepih)
                                .ThenInclude(product => product.Dzaks)
                            .Where(sale => sale.Id == item.ExistingSaleId.Value && !sale.Disabled)
                            .FirstOrDefaultAsync();

                        if (existingSale == null ||
                            (saleEditContext?.IsReservation == true && !existingSale.IsReservation))
                        {
                            return NotFound(Inventar.Resources.Resource.ProductNotFound);
                        }

                        var maximumQuantity = existingSale.Quantity;
                        if (saleEditContext?.IsReservation == true)
                        {
                            if (item.PoMjeri)
                            {
                                var consumedLength = item.ConsumedLengthPerUnit ?? existingSale.ConsumedLength ?? 0;
                                var remainingLength = await GetRemainingPoMjeriLengthAsync(existingSale.Tepih);
                                maximumQuantity = consumedLength > 0
                                    ? existingSale.Quantity + (remainingLength / consumedLength)
                                    : existingSale.Quantity;
                            }
                            else
                            {
                                var reservedByOtherReservations = Math.Max(
                                    existingSale.Tepih.ReservedQuantity - existingSale.Quantity,
                                    0);
                                maximumQuantity = Math.Max(
                                    DzakHelper.CalculateEffectiveQuantity(existingSale.Tepih.Quantity, existingSale.Tepih.Dzaks) -
                                    reservedByOtherReservations,
                                    0);
                            }
                        }

                        // Existing normal sales may only be restored to their original quantity.
                        // A reservation can also be increased, up to stock not held by another reservation.
                        if (quantity.Value < 0 || quantity.Value > maximumQuantity)
                        {
                            return Json(new
                            {
                                qty = item.Quantity,
                                m2Total = item.M2Total,
                                priceTotal = item.PriceTotal,
                                message = Inventar.Resources.Resource.InvalidQuantity
                            });
                        }

                        item.Quantity = quantity.Value;
                        RecalculateScannedProductTotals(item);
                        HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProds));

                        return Json(new
                        {
                            qty = item.Quantity,
                            m2Total = item.M2Total,
                            priceTotal = item.PriceTotal
                        });
                    }

                    return Json(new
                    {
                        qty = item.Quantity,
                        m2Total = item.M2Total,
                        priceTotal = item.PriceTotal,
                        message = GetLocalizedText(
                            "ExistingSaleQuantityLocked",
                            "An existing sale quantity cannot be changed while adding a new sale.")
                    });
                }

                if (quantity.HasValue)
                {
                    if (quantity.Value < 1)
                    {
                        return Json(new
                        {
                            qty = item.Quantity,
                            m2Total = item.M2Total,
                            priceTotal = item.PriceTotal,
                            maxQty = item.MaxAvailableQuantity,
                            message = Inventar.Resources.Resource.InvalidQuantity
                        });
                    }

                    if (item.PoMjeri)
                    {
                        var product = await _context.Tepisi.FirstOrDefaultAsync(p => p.Id == item.Id && !p.Disabled);
                        if (product == null)
                        {
                            return NotFound(Inventar.Resources.Resource.ProductNotFound);
                        }

                        var availableLength = await GetSessionAwareRemainingLengthAsync(product, item.LineId);
                        item.MaxAvailableQuantity = PoMjeriHelper.CalculateMaxAvailableQuantity(
                            product.Width ?? 0,
                            availableLength,
                            item.Width ?? 0,
                            item.Length ?? 0);

                        if (quantity.Value > item.MaxAvailableQuantity)
                        {
                            item.Quantity = Math.Max(item.MaxAvailableQuantity, 1);
                            RecalculateScannedProductTotals(item);
                            HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProds));

                            return Json(new
                            {
                                qty = item.Quantity,
                                m2Total = item.M2Total,
                                priceTotal = item.PriceTotal,
                                maxQty = item.MaxAvailableQuantity,
                                message = string.Format(CultureInfo.CurrentCulture, Inventar.Resources.Resource.MaxPiecesForGivenProduct, item.MaxAvailableQuantity)
                            });
                        }
                    }

                    item.Quantity = quantity.Value;
                }
                else if (action == "increase")
                {
                    if (item.PoMjeri)
                    {
                        var product = await _context.Tepisi.FirstOrDefaultAsync(p => p.Id == item.Id && !p.Disabled);
                        if (product == null)
                        {
                            return NotFound(Inventar.Resources.Resource.ProductNotFound);
                        }

                        var availableLength = await GetSessionAwareRemainingLengthAsync(product, item.LineId);
                        item.MaxAvailableQuantity = PoMjeriHelper.CalculateMaxAvailableQuantity(
                            product.Width ?? 0,
                            availableLength,
                            item.Width ?? 0,
                            item.Length ?? 0);

                        if (item.Quantity >= item.MaxAvailableQuantity)
                        {
                            return Json(new
                            {
                                qty = item.Quantity,
                                m2Total = item.M2Total,
                                message = string.Format(CultureInfo.CurrentCulture, Inventar.Resources.Resource.MaxPiecesForGivenProduct, item.MaxAvailableQuantity)
                            });
                        }
                    }

                    item.Quantity += 1;
                }
                else if (action == "decrease" && item.Quantity > 1)
                {
                    item.Quantity -= 1;
                }

                RecalculateScannedProductTotals(item);

                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProds));

                var response = new
                {
                    qty = item.Quantity,
                    m2Total = item.M2Total,
                    priceTotal = item.PriceTotal,
                    maxQty = item.MaxAvailableQuantity
                };

                return Json(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while updating quantity for scanned product line {LineId}", lineId);
                return StatusCode(500, Inventar.Resources.Resource.ErrorUpdatingQuantity);
            }
        }

        [HttpGet]
        public async Task<JsonResult> SearchPeople(string query)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(query))
                {
                    return Json(new List<string>());
                }

                var matches = await _context.Kupci
                    .Where(p => p.CustomerFullName.Contains(query))
                    .Select(p => p.CustomerFullName)
                    .ToListAsync();

                return Json(matches);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SearchPeople failed for query: {Query}", query);
                return Json(new { error = "An error occurred while searching." });
            }
        }


        private static iText.Kernel.Colors.DeviceRgb CreatePdfRgbColor(string hexColor)
        {
            var translatedColor = System.Drawing.ColorTranslator.FromHtml(hexColor);
            return new iText.Kernel.Colors.DeviceRgb(translatedColor.R, translatedColor.G, translatedColor.B);
        }

        private static Cell ApplyPdfBackground(Cell cell, string? backgroundColorHex)
        {
            if (!string.IsNullOrWhiteSpace(backgroundColorHex))
            {
                cell.SetBackgroundColor(CreatePdfRgbColor(backgroundColorHex));
            }

            return cell;
        }

        private static void ApplyExcelRowBackground(IXLRow row, string? backgroundColorHex)
        {
            if (!string.IsNullOrWhiteSpace(backgroundColorHex))
            {
                row.Style.Fill.BackgroundColor = XLColor.FromHtml(backgroundColorHex);
            }
        }

        private static string BuildExcelSumFormulaForSpecificRows(int columnNumber, IEnumerable<int> rowNumbers)
        {
            var references = rowNumbers
                .Where(rowNumber => rowNumber > 0)
                .Select(rowNumber => $"{XLHelper.GetColumnLetterFromNumber(columnNumber)}{rowNumber}")
                .ToArray();

            return references.Length > 0
                ? $"=SUM({string.Join(",", references)})"
                : "=0";
        }

        private static string BuildExcelSumFormulaForRange(int columnNumber, int startRow, int endRow)
        {
            if (startRow <= 0 || endRow < startRow)
            {
                return "=0";
            }

            var columnLetter = XLHelper.GetColumnLetterFromNumber(columnNumber);
            return $"=SUM({columnLetter}{startRow}:{columnLetter}{endRow})";
        }

        private Cell CreateCenteredCell(string text, string? backgroundColorHex = null)
        {
            return ApplyPdfBackground(new Cell()
                .Add(new iText.Layout.Element.Paragraph(text))
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                    .SetPadding(1)
                    .SetHeight(10), backgroundColorHex);
        }
        private Cell CreateCenteredBoldCell(string text)
        {
            var paragraph = new iText.Layout.Element.Paragraph(text)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SetFontSize(9)
                .SimulateBold();
            return new Cell()
                .Add(paragraph)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                    .SetPadding(1);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult ExportQrScanningReceiptPdf()
        {
            var scannedProducts = GetScannedProducts();
            if (scannedProducts.Count == 0)
            {
                return BadRequest(GetLocalizedText("NoProductsToExport", "No products to export."));
            }

            try
            {
                var saleEditContext = SaleEditSession.Get(HttpContext.Session);
                var receiptTitle = string.IsNullOrWhiteSpace(saleEditContext?.CustomerFullName)
                    ? Inventar.Resources.Resource.ScanQRCode
                    : saleEditContext.CustomerFullName.ToUpper(CultureInfo.CurrentCulture);
                var receiptTime = saleEditContext?.SaleTime ?? DateTime.Now;
                var pdfBytes = GenerateQrScanningReceiptPdf(
                    scannedProducts,
                    BuildSellerName(),
                    receiptTitle,
                    receiptTime);

                var fileName = BuildSafeExportFileName(
                    $"QR Scan {DateTime.Now:dd-MM-yyyy HH.mm}",
                    "pdf");
                return File(pdfBytes, "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to export the QR scanning receipt PDF.");
                return StatusCode(500, GetLocalizedText("ErrorExportingPdf", "An error occurred while exporting PDF."));
            }
        }

        private byte[] GenerateQrScanningReceiptPdf(
            IReadOnlyCollection<ScannedProductViewModel> scannedProducts,
            string sellerName,
            string receiptTitle,
            DateTime receiptTime)
        {
            using var stream = new MemoryStream();
            using var writer = new PdfWriter(stream);
            using var pdf = new PdfDocument(writer);
            using var document = new Document(pdf, PageSize.A5);

            document.SetMargins(20, 10, 20, 10);
            document.SetFontSize(7);

            var fontPath = System.IO.Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
            if (!System.IO.File.Exists(fontPath))
            {
                throw new FileNotFoundException("The PDF font file was not found.", fontPath);
            }

            var font = PdfFontFactory.CreateFont(
                fontPath,
                PdfEncodings.IDENTITY_H,
                EmbeddingStrategy.PREFER_EMBEDDED);
            document.SetFont(font);
            ExportPrintDateHelper.AddPdfHeader(pdf, font);

            var headerTable = new Table(3)
                .UseAllAvailableWidth()
                .SetMarginBottom(5);
            headerTable.AddCell(new Cell()
                .Add(new Paragraph($"{Inventar.Resources.Resource.Seller}: {sellerName}"))
                .SetBorder(Border.NO_BORDER)
                .SetTextAlignment(TextAlignment.LEFT));
            headerTable.AddCell(new Cell()
                .Add(new Paragraph(receiptTitle).SetFontSize(10).SimulateBold())
                .SetBorder(Border.NO_BORDER)
                .SetTextAlignment(TextAlignment.CENTER));
            headerTable.AddCell(new Cell()
                .Add(new Paragraph($"{Inventar.Resources.Resource.Time}: {receiptTime:dd/MM/yyyy HH:mm:ss}"))
                .SetBorder(Border.NO_BORDER)
                .SetTextAlignment(TextAlignment.RIGHT));
            document.Add(headerTable);
            document.Add(new Paragraph("\n"));

            var isAdministrator = User.Identity?.IsAuthenticated == true &&
                (User.IsInRole("admin") || User.IsInRole("superadmin"));

            if (isAdministrator)
            {
                AddQrScanningAdministratorReceiptTable(document, scannedProducts);
            }
            else
            {
                AddQrScanningEmployeeReceiptTable(document, scannedProducts);
            }

            document.Close();
            return stream.ToArray();
        }

        private void AddQrScanningAdministratorReceiptTable(
            Document document,
            IReadOnlyCollection<ScannedProductViewModel> scannedProducts)
        {
            var headers = new[]
            {
                Inventar.Resources.Resource.ProductNumber,
                Inventar.Resources.Resource.Name,
                Inventar.Resources.Resource.Price,
                "Rabat %",
                Inventar.Resources.Resource.Size,
                Inventar.Resources.Resource.Quantity,
                "m²",
                Inventar.Resources.Resource.M2Total,
                Inventar.Resources.Resource.Amount
            };
            var table = CreateQrScanningReceiptTable(headers);

            var groupedProducts = scannedProducts
                .GroupBy(product => new
                {
                    product.ProductNumber,
                    product.Name,
                    product.Price,
                    Rabat = product.Rabat ?? product.GeneralRabat,
                    product.Width,
                    product.Length,
                    product.M2PerUnit,
                    product.PerM2,
                    product.PoMjeri,
                    product.IsDzakSale
                })
                .Select(group => new
                {
                    group.Key.ProductNumber,
                    group.Key.Name,
                    group.Key.Price,
                    group.Key.Rabat,
                    group.Key.Width,
                    group.Key.Length,
                    group.Key.M2PerUnit,
                    group.Key.PerM2,
                    group.Key.PoMjeri,
                    group.Key.IsDzakSale,
                    Quantity = group.Sum(product => product.Quantity),
                    M2Total = group.Any(product => product.M2Total.HasValue)
                        ? group.Sum(product => product.M2Total ?? 0m)
                        : (decimal?)null,
                    PriceTotal = group.Sum(product => product.PriceTotal)
                })
                .OrderBy(product => QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri) || product.M2PerUnit.HasValue ? 0 : 1)
                .ThenBy(product => product.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(product => product.ProductNumber ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(product => BuildQrReceiptSize(product.Width, product.Length), StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var totalQuantityPerM2 = 0;
            var totalQuantityPerUnit = 0;
            decimal totalM2 = 0m;
            decimal totalAmount = 0m;

            foreach (var product in groupedProducts)
            {
                var isM2Like = QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri) || product.M2PerUnit.HasValue;
                var rowBackgroundColor = product.IsDzakSale ? DzakRowHighlightHex : null;
                var discountedPrice = DecimalPrecision.Round(product.Price * (1m - product.Rabat / 100m));

                table.AddCell(CreateQrReceiptCell(product.ProductNumber, backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(product.Name, backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(
                    $"{DecimalPrecision.Format(discountedPrice)}€",
                    backgroundColorHex: rowBackgroundColor,
                    fontColor: discountedPrice == 0m ? CreateQrReceiptColor("#FF4500") : null));
                table.AddCell(CreateQrReceiptCell(
                    DecimalPrecision.Format(product.Rabat),
                    backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(
                    BuildQrReceiptSize(product.Width, product.Length),
                    backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(
                    product.Quantity.ToString(CultureInfo.InvariantCulture),
                    backgroundColorHex: rowBackgroundColor,
                    fontColor: isM2Like ? CreateQrReceiptColor("#008000") : null));
                table.AddCell(CreateQrReceiptCell(
                    DecimalPrecision.FormatOrEmpty(product.M2PerUnit),
                    backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(
                    DecimalPrecision.FormatOrEmpty(product.M2Total),
                    backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(
                    $"{DecimalPrecision.Format(product.PriceTotal)}€",
                    backgroundColorHex: rowBackgroundColor,
                    fontColor: product.PriceTotal == 0m ? CreateQrReceiptColor("#FF4500") : null));

                totalM2 += product.M2Total ?? 0m;
                totalAmount += product.PriceTotal;
                if (isM2Like)
                {
                    totalQuantityPerM2 += product.Quantity;
                }
                else
                {
                    totalQuantityPerUnit += product.Quantity;
                }
            }

            AddQrScanningReceiptTotals(
                table,
                headers.Length,
                quantityColumnIndex: 5,
                m2TotalColumnIndex: 7,
                amountColumnIndex: 8,
                totalQuantityPerM2,
                totalQuantityPerUnit,
                totalM2,
                totalAmount);
            document.Add(table);
        }

        private void AddQrScanningEmployeeReceiptTable(
            Document document,
            IReadOnlyCollection<ScannedProductViewModel> scannedProducts)
        {
            var headers = new[]
            {
                Inventar.Resources.Resource.ProductNumber,
                Inventar.Resources.Resource.Name,
                Inventar.Resources.Resource.Size,
                Inventar.Resources.Resource.Quantity
            };
            var table = CreateQrScanningReceiptTable(headers);

            var groupedProducts = scannedProducts
                .GroupBy(product => new
                {
                    product.ProductNumber,
                    product.Name,
                    product.Width,
                    product.Length,
                    product.M2PerUnit,
                    product.PerM2,
                    product.PoMjeri,
                    product.IsDzakSale
                })
                .Select(group => new
                {
                    group.Key.ProductNumber,
                    group.Key.Name,
                    group.Key.Width,
                    group.Key.Length,
                    group.Key.M2PerUnit,
                    group.Key.PerM2,
                    group.Key.PoMjeri,
                    group.Key.IsDzakSale,
                    Quantity = group.Sum(product => product.Quantity)
                })
                .OrderBy(product => QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri) || product.M2PerUnit.HasValue ? 0 : 1)
                .ThenBy(product => product.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(product => product.ProductNumber ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(product => BuildQrReceiptSize(product.Width, product.Length), StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var totalQuantityPerM2 = 0;
            var totalQuantityPerUnit = 0;

            foreach (var product in groupedProducts)
            {
                var isM2Like = QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri) || product.M2PerUnit.HasValue;
                var rowBackgroundColor = product.IsDzakSale ? DzakRowHighlightHex : null;

                table.AddCell(CreateQrReceiptCell(product.ProductNumber, backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(product.Name, backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(
                    BuildQrReceiptSize(product.Width, product.Length),
                    backgroundColorHex: rowBackgroundColor));
                table.AddCell(CreateQrReceiptCell(
                    product.Quantity.ToString(CultureInfo.InvariantCulture),
                    backgroundColorHex: rowBackgroundColor,
                    fontColor: isM2Like ? CreateQrReceiptColor("#008000") : null));

                if (isM2Like)
                {
                    totalQuantityPerM2 += product.Quantity;
                }
                else
                {
                    totalQuantityPerUnit += product.Quantity;
                }
            }

            AddQrScanningReceiptTotals(
                table,
                headers.Length,
                quantityColumnIndex: 3,
                m2TotalColumnIndex: null,
                amountColumnIndex: null,
                totalQuantityPerM2,
                totalQuantityPerUnit,
                totalM2: null,
                totalAmount: null);
            document.Add(table);
        }

        private Table CreateQrScanningReceiptTable(IReadOnlyList<string> headers)
        {
            var table = new Table(headers.Count).UseAllAvailableWidth();
            foreach (var header in headers)
            {
                table.AddHeaderCell(CreateQrReceiptCell(
                    header,
                    bold: true,
                    backgroundColorHex: "#D3D3D3"));
            }

            return table;
        }

        private void AddQrScanningReceiptTotals(
            Table table,
            int columnCount,
            int quantityColumnIndex,
            int? m2TotalColumnIndex,
            int? amountColumnIndex,
            int totalQuantityPerM2,
            int totalQuantityPerUnit,
            decimal? totalM2,
            decimal? totalAmount)
        {
            AddQrScanningReceiptSummaryRow(
                table,
                columnCount,
                quantityColumnIndex,
                $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerM2})",
                totalQuantityPerM2.ToString(CultureInfo.InvariantCulture),
                "#F2F2F2",
                CreateQrReceiptColor("#008000"));
            AddQrScanningReceiptSummaryRow(
                table,
                columnCount,
                quantityColumnIndex,
                $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerUnit})",
                totalQuantityPerUnit.ToString(CultureInfo.InvariantCulture),
                "#F2F2F2");

            var overallValues = new Dictionary<int, string>
            {
                [quantityColumnIndex] = (totalQuantityPerM2 + totalQuantityPerUnit).ToString(CultureInfo.InvariantCulture)
            };
            if (m2TotalColumnIndex.HasValue && totalM2.HasValue)
            {
                overallValues[m2TotalColumnIndex.Value] = DecimalPrecision.Format(totalM2.Value);
            }

            if (amountColumnIndex.HasValue && totalAmount.HasValue)
            {
                overallValues[amountColumnIndex.Value] = $"{DecimalPrecision.Format(totalAmount.Value)}€";
            }

            AddQrScanningReceiptSummaryRow(
                table,
                columnCount,
                overallValues,
                $"{Inventar.Resources.Resource.Total}:",
                "#D9EAD3",
                amountColumnIndex.HasValue && totalAmount == 0m
                    ? new Dictionary<int, iText.Kernel.Colors.Color>
                    {
                        [amountColumnIndex.Value] = CreateQrReceiptColor("#FF4500")
                    }
                    : null);
        }

        private void AddQrScanningReceiptSummaryRow(
            Table table,
            int columnCount,
            int valueColumnIndex,
            string label,
            string value,
            string backgroundColorHex,
            iText.Kernel.Colors.Color? valueColor = null)
        {
            AddQrScanningReceiptSummaryRow(
                table,
                columnCount,
                new Dictionary<int, string> { [valueColumnIndex] = value },
                label,
                backgroundColorHex,
                valueColor == null
                    ? null
                    : new Dictionary<int, iText.Kernel.Colors.Color> { [valueColumnIndex] = valueColor });
        }

        private void AddQrScanningReceiptSummaryRow(
            Table table,
            int columnCount,
            IReadOnlyDictionary<int, string> valuesByColumn,
            string label,
            string backgroundColorHex,
            IReadOnlyDictionary<int, iText.Kernel.Colors.Color>? valueColors = null)
        {
            var firstValueColumn = valuesByColumn.Keys.Min();
            if (firstValueColumn > 0)
            {
                table.AddCell(CreateQrReceiptCell(
                    label,
                    bold: true,
                    backgroundColorHex: backgroundColorHex,
                    columnSpan: firstValueColumn));
            }

            for (var columnIndex = firstValueColumn; columnIndex < columnCount; columnIndex++)
            {
                valuesByColumn.TryGetValue(columnIndex, out var value);
                iText.Kernel.Colors.Color? valueColor = null;
                if (valueColors != null)
                {
                    valueColors.TryGetValue(columnIndex, out valueColor);
                }

                table.AddCell(CreateQrReceiptCell(
                    value ?? string.Empty,
                    bold: true,
                    backgroundColorHex: backgroundColorHex,
                    fontColor: valueColor));
            }
        }

        private static string BuildQrReceiptSize(int? width, int? length)
        {
            return width.HasValue && length.HasValue
                ? $"{width.Value}X{length.Value}"
                : string.Empty;
        }

        private static iText.Kernel.Colors.DeviceRgb CreateQrReceiptColor(string hexColor)
        {
            var color = System.Drawing.ColorTranslator.FromHtml(hexColor);
            return new iText.Kernel.Colors.DeviceRgb(color.R, color.G, color.B);
        }

        private static Cell CreateQrReceiptCell(
            string? text,
            bool bold = false,
            string? backgroundColorHex = null,
            iText.Kernel.Colors.Color? fontColor = null,
            int columnSpan = 1)
        {
            var paragraph = new Paragraph(text ?? string.Empty);
            if (bold)
            {
                paragraph.SimulateBold();
            }

            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            var cell = new Cell(1, columnSpan)
                .Add(paragraph)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SetPadding(1)
                .SetHeight(10);
            if (!string.IsNullOrWhiteSpace(backgroundColorHex))
            {
                cell.SetBackgroundColor(CreateQrReceiptColor(backgroundColorHex));
            }

            return cell;
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult ExportScannedProductsTableToPdf([FromBody] ScannedTableExportRequest request)
        {
            if (!HasScannedTableExportData(request))
            {
                return BadRequest(GetLocalizedText("NoProductsToExport", "No products to export."));
            }

            try
            {
                byte[] pdfBytes;
                using (var stream = new MemoryStream())
                {
                    using (var writer = new PdfWriter(stream))
                    using (var pdf = new PdfDocument(writer))
                    using (var document = new Document(pdf, PageSize.A4.Rotate()))
                    {
                        document.SetMargins(24, 20, 24, 20);

                        var fontPath = System.IO.Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                        if (System.IO.File.Exists(fontPath))
                        {
                            var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                            document.SetFont(font);
                            ExportPrintDateHelper.AddPdfHeader(pdf, font);
                        }

                        if (!string.IsNullOrWhiteSpace(request.Heading))
                        {
                            document.Add(new Paragraph(request.Heading)
                                .SetTextAlignment(TextAlignment.CENTER)
                                .SetFontSize(14)
                                .SimulateBold()
                                .SetMarginBottom(12));
                        }

                        var columnCount = request.ColumnHeaders.Count;
                        var discountedPriceColumnIndexes = request.ColumnHeaders
                            .Select((header, index) => new { Header = header, Index = index })
                            .Where(item =>
                                string.Equals(item.Header?.Trim(), "€ - %", StringComparison.Ordinal) ||
                                IsExcelHeader(item.Header, AppResource.DiscountedPrice) ||
                                IsExcelHeader(item.Header, AppResource.PriceWithRabat))
                            .Select(item => item.Index)
                            .ToHashSet();
                        var widths = Enumerable.Repeat(1f, columnCount).ToArray();
                        var table = new Table(UnitValue.CreatePercentArray(widths)).UseAllAvailableWidth();

                        foreach (var header in request.ColumnHeaders)
                        {
                            table.AddHeaderCell(new Cell()
                                .Add(new Paragraph(header ?? string.Empty).SetFontSize(9).SimulateBold())
                                .SetTextAlignment(TextAlignment.CENTER)
                                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                                .SetBackgroundColor(iText.Kernel.Colors.ColorConstants.LIGHT_GRAY)
                                .SetPadding(4));
                        }

                        for (var requestRowIndex = 0; requestRowIndex < request.Rows.Count; requestRowIndex++)
                        {
                            var row = request.Rows[requestRowIndex];
                            var rowBackgroundColor = request.RowBackgroundColors.Count > requestRowIndex
                                ? request.RowBackgroundColors[requestRowIndex]
                                : null;

                            for (var columnIndex = 0; columnIndex < request.ColumnHeaders.Count; columnIndex++)
                            {
                                var cellValue = columnIndex < row.Count ? row[columnIndex] ?? string.Empty : string.Empty;
                                var paragraph = new Paragraph(cellValue).SetFontSize(8);
                                if (discountedPriceColumnIndexes.Contains(columnIndex))
                                {
                                    paragraph.SimulateBold();
                                }

                                table.AddCell(ApplyPdfBackground(new Cell()
                                    .Add(paragraph)
                                    .SetTextAlignment(TextAlignment.CENTER)
                                    .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                                    .SetPadding(4), rowBackgroundColor));
                            }
                        }

                        document.Add(table);
                        document.Close();
                    }

                    pdfBytes = stream.ToArray();
                }

                var fileName = BuildSafeExportFileName(request.FileNameBase, "pdf");
                return File(pdfBytes, "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to export scanned products table to PDF.");
                return StatusCode(500, GetLocalizedText("ErrorExportingPdf", "An error occurred while exporting PDF."));
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult ExportScannedProductsTableToExcel([FromBody] ScannedTableExportRequest request)
        {
            if (!HasScannedTableExportData(request))
            {
                return BadRequest(GetLocalizedText("NoProductsToExport", "No products to export."));
            }

            try
            {
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("Products");
                var columnCount = request.ColumnHeaders.Count;

                var currentRow = 1;
                if (!string.IsNullOrWhiteSpace(request.Heading))
                {
                    worksheet.Range(currentRow, 1, currentRow, columnCount).Merge().Value = request.Heading;
                    worksheet.Range(currentRow, 1, currentRow, columnCount).Style.Font.Bold = true;
                    worksheet.Range(currentRow, 1, currentRow, columnCount).Style.Font.FontSize = 14;
                    worksheet.Range(currentRow, 1, currentRow, columnCount).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    currentRow += 2;
                }

                for (var columnIndex = 0; columnIndex < columnCount; columnIndex++)
                {
                    var headerCell = worksheet.Cell(currentRow, columnIndex + 1);
                    headerCell.Value = request.ColumnHeaders[columnIndex];
                    headerCell.Style.Font.Bold = true;
                    headerCell.Style.Fill.BackgroundColor = XLColor.LightGray;
                    headerCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    headerCell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                }

                var dataStartRow = currentRow + 1;
                var rowIndex = dataStartRow;

                for (var requestRowIndex = 0; requestRowIndex < request.Rows.Count; requestRowIndex++)
                {
                    var row = request.Rows[requestRowIndex];
                    for (var columnIndex = 0; columnIndex < columnCount; columnIndex++)
                    {
                        var cell = worksheet.Cell(rowIndex, columnIndex + 1);
                        var headerText = request.ColumnHeaders[columnIndex];
                        var rawValue = columnIndex < row.Count ? row[columnIndex] ?? string.Empty : string.Empty;

                        if ((IsExcelHeader(headerText, AppResource.Price) ||
                             string.Equals(headerText?.Trim(), "€ - %", StringComparison.Ordinal)) &&
                            TryParseExcelDecimal(rawValue) is { } priceValue)
                        {
                            cell.Value = priceValue;
                            cell.Style.NumberFormat.Format = "0.00\"€\"";
                        }
                        else if (string.Equals(headerText?.Trim(), "Rabat %", StringComparison.Ordinal) &&
                                 TryParseExcelDecimal(rawValue) is { } rabatValue)
                        {
                            cell.Value = rabatValue;
                            cell.Style.NumberFormat.Format = "0.00";
                        }
                        else if (IsExcelHeader(headerText, AppResource.Quantity) && TryParseExcelInteger(rawValue) is { } quantityValue)
                        {
                            cell.Value = quantityValue;
                            cell.Style.NumberFormat.Format = "0";
                        }
                        else
                        {
                            cell.Value = rawValue;
                        }

                        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                        cell.Style.Alignment.WrapText = true;
                        if (string.Equals(headerText?.Trim(), "€ - %", StringComparison.Ordinal) ||
                            IsExcelHeader(headerText, AppResource.DiscountedPrice) ||
                            IsExcelHeader(headerText, AppResource.PriceWithRabat))
                        {
                            cell.Style.Font.Bold = true;
                        }
                    }

                    if (request.RowBackgroundColors.Count > requestRowIndex)
                    {
                        ApplyExcelRowBackground(worksheet.Row(rowIndex), request.RowBackgroundColors[requestRowIndex]);
                    }

                    rowIndex++;
                }

                var dataEndRow = rowIndex - 1;
                var tableRange = worksheet.Range(currentRow, 1, dataEndRow, columnCount);
                tableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                tableRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

                worksheet.Columns(1, columnCount).AdjustToContents();

                using var stream = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook);
                workbook.SaveAs(stream);

                var fileName = BuildSafeExportFileName(request.FileNameBase, "xlsx");
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to export scanned products table to Excel.");
                return StatusCode(500, GetLocalizedText("ErrorExportingExcel", "An error occurred while exporting Excel."));
            }
        }

        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> ManuallyAddProduct(int id, bool subtractionMode = false)
        {
            try
            {
                var item = _context.Tepisi.FirstOrDefault(i => i.Id == id);
                if (item == null || item.Disabled == true || item.CreatedForDirectSale)
                {
                    TempData["ProductNotFound"] = Inventar.Resources.Resource.ProductNotFound;
                    _logger.LogWarning("ManuallyAddProduct: product with id {ProductId} was not found!", id);
                    return RedirectToAction("QRCodeScanning");
                }

                var scannedProds = GetScannedProducts();
                if (subtractionMode)
                {
                    if (!TrySubtractScannedProduct(scannedProds, item, out _))
                    {
                        TempData["ProductNotFound"] = GetLocalizedText(
                            "ProductNotInCartForSubtraction",
                            "The selected product is not in the cart.");
                    }
                    else
                    {
                        HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProds));
                    }

                    return RedirectToAction("QRCodeScanning", "InventoryItem");
                }

                if (item.PoMjeri)
                {
                    TempData["ProductNotFound"] = Inventar.Resources.Resource.FirstEnterTheCorrectDimensions;
                    return RedirectToAction("QRCodeScanning");
                }

                await AddOrIncrementRegularScannedProductAsync(scannedProds, item);

                HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProds));
                return RedirectToAction("QRCodeScanning", "InventoryItem");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to manually add product with id {ProductId}", id);
                return StatusCode(500, "An unexpected error occurred while manually adding the product.");
            }
        }


        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> ClearSession()
        {
            try
            {
                var saleEditContext = SaleEditSession.Get(HttpContext.Session);
                if (saleEditContext != null)
                {
                    _sessionService.ClearScannedProducts(HttpContext.Session);
                    SaleEditSession.Clear(HttpContext.Session);
                    return Ok(new { redirectUrl = saleEditContext.ReturnToDetailsUrl });
                }

                var scannedProducts = GetScannedProducts();
                var directSaleIds = scannedProducts
                    .Where(item => item.IsNonInventoryDirectSaleProduct)
                    .Select(item => item.Id)
                    .ToList();

                if (directSaleIds.Count > 0)
                {
                    await DeleteDirectSaleProductsIfUnusedAsync(directSaleIds);
                }

                _sessionService.ClearScannedProducts(HttpContext.Session);
                return Ok(new { redirectUrl = (string?)null });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to clear 'scannedProducts' from session.");
                return StatusCode(500, "An error occurred while clearing session data.");
            }
        }

        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> SearchTepisi(
            string productNumber,
            string name,
            string model,
            string color,
            string size,
            bool exactProductNumber = false,
            bool exactName = false,
            bool exactModel = false,
            bool exactColor = false,
            bool exactSize = false,
            bool bulkMode = false,
            bool returnMode = false)
        {
            var canSearchByProductNumber = User.IsInRole("admin") || User.IsInRole("superadmin");
            if (!canSearchByProductNumber)
            {
                productNumber = string.Empty;
                exactProductNumber = false;
                bulkMode = false;
            }

            bool allEmpty =
                string.IsNullOrWhiteSpace(productNumber) &&
                string.IsNullOrWhiteSpace(name) &&
                string.IsNullOrWhiteSpace(model) &&
                string.IsNullOrWhiteSpace(color) &&
                string.IsNullOrWhiteSpace(size);

            if (allEmpty)
                return Json(new List<object>()); // return empty

            var query = _context.Tepisi.AsQueryable();

            // Match every entered word independently, like the smart DataTables column filters.
            if (exactProductNumber)
            {
                var normalizedProductNumber = TextEncodingHelper.NormalizeInput(productNumber)?.Trim() ?? string.Empty;
                query = query.Where(product => product.ProductNumber != null && product.ProductNumber.Trim() == normalizedProductNumber);
            }
            else
            {
                foreach (var term in SplitSearchTerms(productNumber))
                    query = query.Where(product => product.ProductNumber != null && product.ProductNumber.Contains(term));
            }

            if (exactName)
            {
                var normalizedName = TextEncodingHelper.NormalizeInput(name)?.Trim() ?? string.Empty;
                query = query.Where(product => product.Name != null && product.Name.Trim() == normalizedName);
            }
            else
            {
                foreach (var term in SplitSearchTerms(name))
                    query = query.Where(product => product.Name != null && product.Name.Contains(term));
            }

            if (exactModel)
            {
                var normalizedModel = TextEncodingHelper.NormalizeInput(model)?.Trim() ?? string.Empty;
                query = query.Where(product => product.Model != null && product.Model.Trim() == normalizedModel);
            }
            else
            {
                foreach (var term in SplitSearchTerms(model))
                    query = query.Where(product => product.Model != null && product.Model.Contains(term));
            }

            if (exactColor)
            {
                var normalizedColor = TextEncodingHelper.NormalizeInput(color)?.Trim() ?? string.Empty;
                query = query.Where(product => product.Color != null && product.Color.Trim() == normalizedColor);
            }
            else
            {
                foreach (var term in SplitSearchTerms(color))
                    query = query.Where(product => product.Color != null && product.Color.Contains(term));
            }

            // 🔥 SIZE FILTER: "50X100", "50X", "50", etc.
            if (!string.IsNullOrWhiteSpace(size))
            {
                var parts = size.Split('X', 'x');

                int? w = null;
                int? l = null;

                if (parts.Length > 0 && int.TryParse(parts[0], out int widthPart))
                    w = widthPart;

                if (parts.Length > 1 && int.TryParse(parts[1], out int lengthPart))
                    l = lengthPart;

                // Match width and length exactly after a dropdown choice; retain partial lookup while typing.
                if (w.HasValue)
                    query = exactSize
                        ? query.Where(t => t.Width == w.Value)
                        : query.Where(t => t.Width.HasValue && t.Width.Value.ToString().StartsWith(w.Value.ToString()));

                // Match length if the user typed its second half.
                if (l.HasValue)
                    query = exactSize
                        ? query.Where(t => t.Length == l.Value)
                        : query.Where(t => t.Length.HasValue && t.Length.Value.ToString().StartsWith(l.Value.ToString()));
            }

            IQueryable<Tepih> matchingProducts;
            if (returnMode)
            {
                var returnContext = ProductReturnSession.Get(HttpContext.Session);
                if (returnContext == null || string.IsNullOrWhiteSpace(returnContext.CustomerFullName))
                {
                    return Json(new List<object>());
                }

                matchingProducts = query.Where(product =>
                    !product.Disabled &&
                    !product.CreatedForDirectSale);
            }
            else
            {
                matchingProducts = query.Where(t =>
                    !t.Disabled &&
                    !t.CreatedForDirectSale &&
                    t.Quantity +
                    (t.Dzaks
                        .Where(dzak => dzak.Sacks > 0 && dzak.Quantity > 0)
                        .Select(dzak => (int?)(dzak.Sacks * dzak.Quantity))
                        .Sum() ?? 0) > t.ReservedQuantity);
            }

            matchingProducts = matchingProducts
                .OrderBy(t => t.Name)
                .ThenBy(t => t.Model)
                .ThenBy(t => t.Color)
                .ThenBy(t => t.Width)
                .ThenBy(t => t.Length)
                .ThenBy(t => t.Id);

            if (!bulkMode)
            {
                matchingProducts = matchingProducts.Take(30);
            }

            var results = await matchingProducts
                .Select(t => new
                {
                    id = t.Id,
                    productNumber = t.ProductNumber,
                    name = t.Name,
                    model = t.Model,
                    color = t.Color,
                    warehouse = t.Warehouse,
                    width = t.Width,
                    length = t.Length,
                    poMjeri = t.PoMjeri,
                    unId = t.UnID,
                    hasDzakInventory = t.Dzaks.Any(dzak => dzak.Sacks > 0 && dzak.Quantity > 0)
                })
                .ToListAsync();

            var remainingLengths = await LoadRemainingPoMjeriLengthsAsync(results.Where(result => result.poMjeri).Select(result => result.id));

            var payload = results.Select(result => new
            {
                result.id,
                productNumber = TextEncodingHelper.Decode(result.productNumber),
                name = TextEncodingHelper.Decode(result.name),
                model = TextEncodingHelper.Decode(result.model),
                color = TextEncodingHelper.Decode(result.color),
                result.warehouse,
                result.width,
                result.length,
                result.poMjeri,
                result.hasDzakInventory,
                unId = TextEncodingHelper.Decode(result.unId),
                remainingWidth = result.poMjeri ? result.width : null,
                remainingLength = result.poMjeri && remainingLengths.TryGetValue(result.id, out var remainingLength) ? remainingLength : (int?)null
            });

            return Json(payload);
        }

        private static IEnumerable<string> SplitSearchTerms(string? value)
        {
            return string.IsNullOrWhiteSpace(value)
                ? []
                : value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }



        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public async Task<IActionResult> AddProductById(int id, bool subtractionMode = false)
        {
            return await ManuallyAddProduct(id, subtractionMode);
        }

        private static void NormalizeProductTextFields(Tepih tepih)
        {
            tepih.Name = TextEncodingHelper.NormalizeInput(tepih.Name) ?? string.Empty;
            tepih.ProductNumber = TextEncodingHelper.NormalizeInput(tepih.ProductNumber) ?? string.Empty;
            tepih.Model = TextEncodingHelper.NormalizeInput(tepih.Model) ?? string.Empty;
            tepih.BroaderCategory = TextEncodingHelper.NormalizeInput(tepih.BroaderCategory);
            tepih.NarrowerCategory = TextEncodingHelper.NormalizeInput(tepih.NarrowerCategory);
            tepih.Shape = TextEncodingHelper.NormalizeInput(tepih.Shape);
            tepih.Warehouse = TextEncodingHelper.NormalizeInput(tepih.Warehouse);
            tepih.Color = TextEncodingHelper.NormalizeInput(tepih.Color) ?? string.Empty;
            tepih.Description = TextEncodingHelper.NormalizeInput(tepih.Description);
            tepih.ShortDescription = TextEncodingHelper.NormalizeInput(tepih.ShortDescription);
            tepih.SeoTitle = TextEncodingHelper.NormalizeInput(tepih.SeoTitle);
            tepih.SeoDescription = TextEncodingHelper.NormalizeInput(tepih.SeoDescription);
            tepih.Slug = TextEncodingHelper.NormalizeInput(tepih.Slug);
            tepih.UnID = TextEncodingHelper.NormalizeInput(tepih.UnID);
        }

        private static void NormalizeProductTextFields(EditTepihViewModel tepih)
        {
            tepih.Name = TextEncodingHelper.NormalizeInput(tepih.Name) ?? string.Empty;
            tepih.ProductNumber = TextEncodingHelper.NormalizeInput(tepih.ProductNumber) ?? string.Empty;
            tepih.Model = TextEncodingHelper.NormalizeInput(tepih.Model) ?? string.Empty;
            tepih.BroaderCategory = TextEncodingHelper.NormalizeInput(tepih.BroaderCategory);
            tepih.NarrowerCategory = TextEncodingHelper.NormalizeInput(tepih.NarrowerCategory);
            tepih.Shape = TextEncodingHelper.NormalizeInput(tepih.Shape);
            tepih.Warehouse = TextEncodingHelper.NormalizeInput(tepih.Warehouse);
            tepih.Color = TextEncodingHelper.NormalizeInput(tepih.Color) ?? string.Empty;
            tepih.Description = TextEncodingHelper.NormalizeInput(tepih.Description);
            tepih.ShortDescription = TextEncodingHelper.NormalizeInput(tepih.ShortDescription);
            tepih.SeoTitle = TextEncodingHelper.NormalizeInput(tepih.SeoTitle);
            tepih.SeoDescription = TextEncodingHelper.NormalizeInput(tepih.SeoDescription);
            tepih.Slug = TextEncodingHelper.NormalizeInput(tepih.Slug);
            tepih.UnID = TextEncodingHelper.NormalizeInput(tepih.UnID);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin,employee")]
        public IActionResult ExportScannedProductsToExcel([FromBody] ScannedProductsOverviewViewModel spovm)
        {
            if (spovm == null || spovm.Products == null || !spovm.Products.Any())
                return BadRequest("No products to export.");

            // Determine sale time
            DateTime saleTime = spovm.PurchaseTime == default ? DateTime.Now : spovm.PurchaseTime;

            // Filename formatting
            var formattedTimeForFile = saleTime.ToString("dd-MM-yyyy HH.mm");
            var custForFile = (spovm.FullName.ToUpper() ?? "").Trim();
            foreach (var c in System.IO.Path.GetInvalidFileNameChars())
                custForFile = custForFile.Replace(c, '-');

            var fileName = $"{formattedTimeForFile} {custForFile}.xlsx";

            // Display time (inside sheet)
            var displaySaleTime = saleTime.ToString("dd-MM-yyyy HH:mm");

            using (var workbook = new XLWorkbook())
            {
                var ws = workbook.Worksheets.Add("Products");

                // === HEADER ROW 1 (customer left, date right) ===
                ws.Range("A1:D1").Merge().Value = custForFile;
                ws.Range("A1:D1").Style.Font.Bold = true;
                ws.Range("A1:D1").Style.Font.FontSize = 14;
                ws.Range("A1:D1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                ws.Range("E1:H1").Merge().Value = displaySaleTime;
                ws.Range("E1:H1").Style.Font.Bold = true;
                ws.Range("E1:H1").Style.Font.FontSize = 14;
                ws.Range("E1:H1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

                // Row 2 empty

                int headerRow = 3;

                // === HEADERS ===
                ws.Cell(headerRow, 1).Value = "";
                ws.Cell(headerRow, 2).Value = "IME ROBA";
                ws.Cell(headerRow, 3).Value = "CIJENA";
                // D & E are "DIMENZIJA"
                ws.Range("D3:E3").Merge().Value = "DIMENZIJA";
                ws.Range("D3:E3").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Range("D3:E3").Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                ws.Cell(headerRow, 6).Value = "KOL.";
                ws.Cell(headerRow, 7).Value = "m²";
                ws.Cell(headerRow, 8).Value = "UKUPNO m²";
                ws.Cell(headerRow, 9).Value = "IZNOS";

                // Style header row
                for (int c = 1; c <= 9; c++)
                {
                    ws.Cell(headerRow, c).Style.Font.Bold = true;
                    ws.Cell(headerRow, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    ws.Cell(headerRow, c).Style.Fill.BackgroundColor = XLColor.LightGray;
                }

                ws.SheetView.FreezeRows(headerRow);

                var groupedProducts = (from p in spovm.Products
                                       group p by new { p.Name, p.Length, p.Width, p.M2PerUnit, p.ProductNumber, p.Price, p.Rabat, p.PerM2, p.PoMjeri, p.IsDzakSale } into g
                                       select new
                                       {
                                           Item = new ReceiptWithSellerViewModel
                                           {
                                               ProductNumber = g.Key.ProductNumber,
                                               Name = g.Key.Name,
                                               Price = g.Average(p => p.Price),
                                               Size = $"{g.Key.Width}X{g.Key.Length}",
                                               Length = g.Key.Length,
                                               Width = g.Key.Width,
                                               M2PerUnit = g.Key.M2PerUnit,
                                               M2Total = g.Sum(p => p.M2Total),
                                               Quantity = g.Sum(p => p.Quantity),
                                               PriceTotal = g.Sum(p => p.PriceTotal),
                                               Rabat = (decimal?)g.Average(p => p.Rabat),
                                               PerM2 = g.Key.PerM2,
                                               PoMjeri = g.Key.PoMjeri,
                                               IsDzakSale = g.Key.IsDzakSale
                                           },
                                           IsM2Like = QuantitySplitHelper.IsM2Like(g.Key.PerM2, g.Key.PoMjeri)
                                       }).ToList();

                // === DATA ROWS ===
                int row = headerRow + 1;
                var quantityPerM2Rows = new List<int>();
                var quantityPerUnitRows = new List<int>();
                foreach (var groupedProduct in groupedProducts) //spovm.Products
                {
                    var p = groupedProduct.Item;
                    string sizeText = (p.Width.HasValue && p.Length.HasValue) ? $"{p.Width}X{p.Length}" : "";

                    var m2PerUnit = DecimalPrecision.Round(p.M2PerUnit);
                    var m2Total = DecimalPrecision.Round(p.M2Total);
                    var discountedPrice = p.Rabat is > 0
                        ? DecimalPrecision.Round(p.Price * (1m - p.Rabat.Value / 100m))
                        : DecimalPrecision.Round(p.Price);

                    ws.Cell(row, 1).Value = p.ProductNumber ?? "";
                    ws.Cell(row, 2).Value = p.Name ?? "";
                    ws.Cell(row, 2).Style.Alignment.WrapText = true;

                    ws.Cell(row, 3).Value = discountedPrice;
                    ws.Cell(row, 3).Style.NumberFormat.Format = "0.00\"€\"";

                    ws.Cell(row, 4).Value = p.Width.HasValue ? p.Width.Value : "";
                    ws.Cell(row, 4).Style.NumberFormat.Format = "0";

                    ws.Cell(row, 5).Value = p.Length.HasValue ? p.Length.Value : "";
                    ws.Cell(row, 5).Style.NumberFormat.Format = "0";

                    ws.Cell(row, 6).Value = p.Quantity;
                    ws.Cell(row, 6).Style.NumberFormat.Format = "0";
                    if (groupedProduct.IsM2Like)
                    {
                        ws.Cell(row, 6).Style.Font.FontColor = XLColor.Green;
                        quantityPerM2Rows.Add(row);
                    }
                    else
                    {
                        quantityPerUnitRows.Add(row);
                    }

                    // m2 per unit
                    if (m2PerUnit.HasValue)
                    {
                        ws.Cell(row, 7).Value = m2PerUnit.Value;
                        ws.Cell(row, 7).Style.NumberFormat.Format = "0.00";
                    }
                    else ws.Cell(row, 7).Value = "";

                    // Keep the export aligned with the canonical server calculation used by the PDF.
                    ws.Cell(row, 8).Value = m2Total.HasValue ? m2Total.Value : string.Empty;
                    ws.Cell(row, 8).Style.NumberFormat.Format = "0.00";

                    ws.Cell(row, 9).Value = DecimalPrecision.Round(p.PriceTotal);
                    ws.Cell(row, 9).Style.NumberFormat.Format = "0.00\"€\"";

                    for (int c = 1; c <= 9; c++)
                    {
                        ws.Cell(row, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        ws.Cell(row, c).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    }

                    if (p.IsDzakSale)
                    {
                        ApplyExcelRowBackground(ws.Row(row), DzakRowHighlightHex);
                    }

                    row++;
                }

                int dataStart = headerRow + 1;
                int dataEnd = row - 1;

                int totalsPerM2Row = dataEnd + 1;
                int totalsPerUnitRow = totalsPerM2Row + 1;
                int totalsRow = totalsPerUnitRow + 1;

                void StyleTotalsRow(int targetRow, XLColor backgroundColor)
                {
                    for (int c = 1; c <= 9; c++)
                    {
                        ws.Cell(targetRow, c).Style.Fill.BackgroundColor = backgroundColor;
                        ws.Cell(targetRow, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        ws.Cell(targetRow, c).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                        ws.Cell(targetRow, c).Style.Font.Bold = true;
                    }
                }

                ws.Range(totalsPerM2Row, 1, totalsPerM2Row, 5).Merge().Value = $"{AppResource.TotalQuantity} ({AppResource.PerM2})";
                ws.Cell(totalsPerM2Row, 6).FormulaA1 = BuildExcelSumFormulaForSpecificRows(6, quantityPerM2Rows);
                ws.Cell(totalsPerM2Row, 6).Style.NumberFormat.Format = "0";
                ws.Cell(totalsPerM2Row, 6).Style.Font.FontColor = XLColor.Green;
                StyleTotalsRow(totalsPerM2Row, XLColor.FromHtml("#F2F2F2"));
                ws.Cell(totalsPerM2Row, 6).Style.Font.FontColor = XLColor.Green;

                ws.Range(totalsPerUnitRow, 1, totalsPerUnitRow, 5).Merge().Value = $"{AppResource.TotalQuantity} ({AppResource.PerUnit})";
                ws.Cell(totalsPerUnitRow, 6).FormulaA1 = BuildExcelSumFormulaForSpecificRows(6, quantityPerUnitRows);
                ws.Cell(totalsPerUnitRow, 6).Style.NumberFormat.Format = "0";
                StyleTotalsRow(totalsPerUnitRow, XLColor.FromHtml("#F2F2F2"));

                ws.Range(totalsRow, 1, totalsRow, 5).Merge().Value = $"{AppResource.Total}:";
                ws.Cell(totalsRow, 6).FormulaA1 = $"=SUM(F{totalsPerM2Row}:F{totalsPerUnitRow})";
                ws.Cell(totalsRow, 6).Style.NumberFormat.Format = "0";
                ws.Cell(totalsRow, 8).FormulaA1 = BuildExcelSumFormulaForRange(8, dataStart, dataEnd);
                ws.Cell(totalsRow, 8).Style.NumberFormat.Format = "0.00";
                ws.Cell(totalsRow, 9).FormulaA1 = BuildExcelSumFormulaForRange(9, dataStart, dataEnd);
                ws.Cell(totalsRow, 9).Style.NumberFormat.Format = "0.00\"€\"";
                StyleTotalsRow(totalsRow, XLColor.FromHtml("#D9EAD3"));

                // === APPLY BORDERS TO HEADER + DATA + TOTALS ===
                var tableRange = ws.Range(headerRow, 1, totalsRow, 9);
                tableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                tableRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

                // === PAGE SETUP ===
                ws.PageSetup.PageOrientation = XLPageOrientation.Portrait;
                ws.PageSetup.PaperSize = XLPaperSize.A5Paper;
                ws.PageSetup.Margins.Top = 0.25;
                ws.PageSetup.Margins.Bottom = 0.25;
                ws.PageSetup.Margins.Left = 0.2;
                ws.PageSetup.Margins.Right = 0.2;
                ws.PageSetup.FitToPages(1, 0);

                ws.PageSetup.SetRowsToRepeatAtTop(1, headerRow);

                // Widths
                ws.Column(1).Width = 12;
                ws.Column(2).Width = 40;  // NAME priority
                ws.Column(3).Width = 12;
                ws.Column(4).Width = 10;
                ws.Column(5).Width = 10;
                ws.Column(6).Width = 8;
                ws.Column(7).Width = 8;
                ws.Column(8).Width = 10;
                ws.Column(9).Width = 12;

                using var ms = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook);
                workbook.SaveAs(ms);
                return File(ms.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
        }




    }
}
