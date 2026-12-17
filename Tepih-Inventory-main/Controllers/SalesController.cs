using Inventar.Data;
using Inventar.Interfaces;
using Inventar.Models;
using Inventar.Services;
using Inventar.ViewModels.Sales;
using Inventar.ViewModels.Shared;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using static iText.StyledXmlParser.Jsoup.Select.Evaluator;
using Inventar.Migrations;
using Inventar.ViewModels.Inventory;
using iText.IO.Font;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout.Element;
using iText.Layout.Properties;
using Microsoft.Extensions.Logging;
using static iText.Kernel.Font.PdfFontFactory;
using iText.Layout;
using Inventar.Utils;
using System.Globalization;
using System.Security.Claims;
using Newtonsoft.Json;

namespace Inventar.Controllers
{
    [Authorize(Roles = "admin,superadmin,employee")]
    public class SalesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ISalesRepository _salesRepository;
        private readonly ITepihRepository _tepihRepository;
        private readonly ILogger<SalesController> _logger;
        private readonly IBusinessAuditLogger _businessAuditLogger;
        private readonly IRazorPartialRenderer _razorPartialRenderer;
        private const string DailySalesCompletionReviewSessionKey = "sales.daily-completion-review";
        private static readonly string[] DailySalesCompletionColors =
        {
            "#6d28d9", "#dc2626", "#0369a1", "#c2410c",
            "#047857", "#be185d", "#a16207", "#1d4ed8"
        };

        private sealed class DailySalesCompletionReview
        {
            public string CustomerFullName { get; init; } = string.Empty;
            public DateTime SaleDate { get; init; }
            public int StartAfterSaleId { get; init; }
            public int CompletedThroughSaleId { get; init; }
            public int? EditingCompletionId { get; init; }
            public List<int> EligibleSaleIds { get; init; } = new();
        }

        public SalesController(
            ApplicationDbContext context,
            ISalesRepository salesRepository,
            ITepihRepository tepihRepository,
            ILogger<SalesController> logger,
            IBusinessAuditLogger businessAuditLogger,
            IRazorPartialRenderer razorPartialRenderer)
        {
            this._context = context;
            this._salesRepository = salesRepository;
            this._tepihRepository = tepihRepository;
            this._logger = logger;
            _businessAuditLogger = businessAuditLogger;
            _razorPartialRenderer = razorPartialRenderer;
        }

        private bool IsEmployeeOnly() =>
            User.IsInRole("employee") &&
            !User.IsInRole("admin") &&
            !User.IsInRole("superadmin");

        private bool IsAdminSalesUser() =>
            User.IsInRole("admin") || User.IsInRole("superadmin");

        private void SetDailySalesCompletionMembership(Prodaja sale, int? completionId)
        {
            // This workflow can load the same sale through both the filtered candidate query
            // and the full completed-group query. Always update EF's single tracked instance
            // for that key, rather than attaching a duplicate no-tracking instance.
            var trackedEntry = _context.ChangeTracker
                .Entries<Prodaja>()
                .FirstOrDefault(entry => entry.Entity.Id == sale.Id);

            if (trackedEntry != null)
            {
                trackedEntry.Entity.DailySalesCompletionId = completionId;
                trackedEntry.Property(item => item.DailySalesCompletionId).IsModified = true;
                return;
            }

            sale.DailySalesCompletionId = completionId;
            _context.Attach(sale);
            _context.Entry(sale)
                .Property(item => item.DailySalesCompletionId)
                .IsModified = true;
        }

        private DailySalesCompletionReview? GetDailySalesCompletionReview()
        {
            var serializedReview = HttpContext.Session.GetString(DailySalesCompletionReviewSessionKey);
            if (string.IsNullOrWhiteSpace(serializedReview))
            {
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<DailySalesCompletionReview>(serializedReview);
            }
            catch (JsonException)
            {
                HttpContext.Session.Remove(DailySalesCompletionReviewSessionKey);
                return null;
            }
        }

        private async Task<bool> CanCurrentEmployeeViewSalesAsync()
        {
            if (!IsEmployeeOnly())
            {
                return true;
            }

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return !string.IsNullOrWhiteSpace(userId) &&
                await _context.Users
                    .AsNoTracking()
                    .Where(user => user.Id == userId)
                    .Select(user => user.CanViewSales)
                    .FirstOrDefaultAsync();
        }

        private string BuildCurrentActorName()
        {
            var firstName = User.FindFirstValue(ClaimTypes.GivenName);
            var lastName = User.FindFirstValue(ClaimTypes.Surname);
            var fullName = $"{firstName} {lastName}".Trim();

            return string.IsNullOrWhiteSpace(fullName)
                ? (User.Identity?.Name ?? "Employee")
                : fullName;
        }

        public override void OnActionExecuting(ActionExecutingContext context)
        {
            if (IsEmployeeOnly())
            {
                var actionName = context.ActionDescriptor.RouteValues["action"];
                if (!string.Equals(actionName, nameof(Index), StringComparison.Ordinal) &&
                    !string.Equals(actionName, nameof(Reservations), StringComparison.Ordinal) &&
                    !string.Equals(actionName, nameof(Details), StringComparison.Ordinal) &&
                    !string.Equals(actionName, nameof(SaveDetailsChanges), StringComparison.Ordinal) &&
                    !string.Equals(actionName, nameof(AddSale), StringComparison.Ordinal) &&
                    !string.Equals(actionName, nameof(MoveReservationToSales), StringComparison.Ordinal))
                {
                    context.Result = Forbid();
                    return;
                }
            }

            base.OnActionExecuting(context);
        }

        private static int? GetSaleWidth(Tepih product, Prodaja sale)
        {
            return PoMjeriHelper.GetEffectiveWidth(product, sale);
        }

        private static int? GetSaleLength(Tepih product, Prodaja sale)
        {
            return PoMjeriHelper.GetEffectiveLength(product, sale);
        }

        private static decimal? GetSaleM2PerUnit(Tepih product, Prodaja sale)
        {
            return PoMjeriHelper.CalculateM2PerUnit(product.PerM2, GetSaleWidth(product, sale), GetSaleLength(product, sale));
        }

        private static decimal? GetSaleM2Total(Tepih product, Prodaja sale)
        {
            return PoMjeriHelper.CalculateM2Total(product.PerM2, GetSaleWidth(product, sale), GetSaleLength(product, sale), sale.Quantity);
        }

        private void RestoreDzakSaleAllocations(Tepih product, IEnumerable<ProdajaDzakAllocation> allocations)
        {
            var allocationGroups = allocations
                .Where(allocation => allocation.Amount > 0 && allocation.SackCapacity > 0)
                .GroupBy(allocation => new
                {
                    Warehouse = Tepih.TryNormalizeWarehouse(allocation.Warehouse, out var warehouse)
                        ? warehouse
                        : allocation.Warehouse?.Trim(),
                    allocation.SackCapacity
                });

            foreach (var allocationGroup in allocationGroups)
            {
                var matchingDzaks = product.Dzaks
                    .Where(dzak =>
                        dzak.Sacks > 0 &&
                        dzak.Quantity > 0 &&
                        (dzak.SackCapacity > 0 ? dzak.SackCapacity : dzak.Quantity) == allocationGroup.Key.SackCapacity &&
                        string.Equals(
                            Tepih.TryNormalizeWarehouse(dzak.Warehouse, out var warehouse) ? warehouse : dzak.Warehouse?.Trim(),
                            allocationGroup.Key.Warehouse,
                            StringComparison.Ordinal))
                    .ToList();

                var totalUnits = DzakHelper.CalculateUnits(matchingDzaks) + allocationGroup.Sum(allocation => allocation.Amount);

                foreach (var dzak in matchingDzaks)
                {
                    product.Dzaks.Remove(dzak);
                    _context.Dzaks.Remove(dzak);
                }

                foreach (var restoredPart in DzakHelper.BuildRemainingParts(allocationGroup.Key.SackCapacity, totalUnits))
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
        }

        private void DepleteReservedDzakAllocations(Tepih product, IEnumerable<ProdajaDzakAllocation> allocations)
        {
            foreach (var allocationGroup in allocations
                         .Where(allocation => allocation.Amount > 0)
                         .GroupBy(allocation => allocation.SourceDzakId))
            {
                var sourceDzak = product.Dzaks.FirstOrDefault(dzak => dzak.Id == allocationGroup.Key);
                if (sourceDzak == null)
                {
                    throw new InvalidOperationException("A reserved sack allocation is no longer available.");
                }

                var reservedAmount = allocationGroup.Sum(allocation => allocation.Amount);
                var availableAmount = DzakHelper.CalculateUnits(sourceDzak);
                if (reservedAmount > availableAmount)
                {
                    throw new InvalidOperationException("A reserved sack allocation no longer has enough available quantity.");
                }

                var sackCapacity = sourceDzak.SackCapacity > 0
                    ? sourceDzak.SackCapacity
                    : sourceDzak.Quantity;
                var warehouse = sourceDzak.Warehouse;
                product.Dzaks.Remove(sourceDzak);
                _context.Dzaks.Remove(sourceDzak);

                foreach (var remainder in DzakHelper.BuildRemainingParts(sackCapacity, availableAmount - reservedAmount))
                {
                    product.Dzaks.Add(new Dzak
                    {
                        TepihId = product.Id,
                        Sacks = remainder.Sacks,
                        Quantity = remainder.Quantity,
                        SackCapacity = sackCapacity,
                        Warehouse = warehouse
                    });
                }
            }
        }

        private static decimal ApplyDiscount(decimal amount, decimal? rabat)
        {
            if (!rabat.HasValue || rabat.Value <= 0)
            {
                return amount;
            }

            return amount - ((decimal)rabat.Value / 100m * amount);
        }

        private static decimal GetSaleTotalPrice(Tepih product, Prodaja sale)
        {
            return InventoryPricingHelper.CalculateDiscountedLineTotal(
                product.PerM2,
                product.PoMjeri,
                sale.Price,
                GetSaleWidth(product, sale),
                GetSaleLength(product, sale),
                sale.Quantity,
                sale.Rabat);
        }

        private static decimal GetSaleTotalPrice(bool perM2, bool poMjeri, decimal price, int? width, int? length, int quantity, decimal? rabat)
        {
            return InventoryPricingHelper.CalculateDiscountedLineTotal(
                perM2,
                poMjeri,
                price,
                width,
                length,
                quantity,
                rabat);
        }

        private static string FormatSize(int? width, int? length)
        {
            return width.HasValue && length.HasValue
                ? $"{width.Value}X{length.Value}"
                : string.Empty;
        }

        private static string JoinDistinctValues(IEnumerable<string?> values)
        {
            return string.Join(
                ", ",
                values
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value!.Trim())
                    .Distinct(StringComparer.CurrentCultureIgnoreCase)
                    .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase));
        }

        private static string GetLocalizedToggleText(bool groupByDay)
        {
            var culture = CultureInfo.CurrentUICulture.Name.ToLowerInvariant();

            if (culture.StartsWith("sr"))
            {
                return groupByDay
                    ? "Prebaci na razdvojeno po danu"
                    : "Prebaci na grupisano po danu";
            }

            if (culture.StartsWith("tr"))
            {
                return groupByDay
                    ? "Güne göre ayrılmış görünüme geç"
                    : "Güne göre gruplanmış görünüme geç";
            }

            return groupByDay
                ? "Switch to separated by day"
                : "Switch to grouped by day";
        }

        private static int CalculateAvailableQuantity(Tepih product)
        {
            return Math.Max(product.Quantity - product.ReservedQuantity, 0);
        }

        private async Task<int> GetRemainingPoMjeriLengthAsync(Tepih product)
        {
            if (!product.PoMjeri || !product.Length.HasValue)
            {
                return product.Length ?? 0;
            }

            var sales = await _context.Prodaje
                .IgnoreQueryFilters()
                // Archiving a sale must not make an already-cut per-measure product available again.
                .Where(sale => sale.TepihId == product.Id && !sale.IsReservation)
                .AsNoTracking()
                .ToListAsync();

            return PoMjeriHelper.CalculateRemainingLength(product, sales);
        }

        private static decimal ResolveDirectSaleTargetTotal(Prodaja sale, Tepih currentProduct)
        {
            return sale.DirectSaleOriginalTotal ?? GetSaleTotalPrice(currentProduct, sale);
        }

        private static decimal CalculateReplacementPrice(
            decimal targetTotal,
            bool perM2,
            bool poMjeri,
            int? width,
            int? length,
            int quantity,
            decimal? rabat)
        {
            var factor = InventoryPricingHelper.CalculateDiscountedLineTotal(
                perM2,
                poMjeri,
                1m,
                width,
                length,
                quantity,
                rabat);

            if (factor <= 0m)
            {
                return 0m;
            }

            return Math.Round(targetTotal / factor, 4, MidpointRounding.AwayFromZero);
        }

        private async Task<object> BuildPoMjeriReplacementPromptAsync(Tepih product)
        {
            var remainingLength = await GetRemainingPoMjeriLengthAsync(product);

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
                availableRemainingLength = remainingLength,
                remainingSize = PoMjeriHelper.FormatRemainingSize(product.Width, remainingLength)
            };
        }

        private async Task RemoveDirectSaleProductIfUnusedAsync(int productId)
        {
            var product = await _context.Tepisi
                .FirstOrDefaultAsync(item => item.Id == productId && item.CreatedForDirectSale);

            if (product == null)
            {
                return;
            }

            var hasSales = await _context.Prodaje
                .IgnoreQueryFilters()
                .AnyAsync(sale => sale.TepihId == productId && !sale.Disabled);

            if (!hasSales)
            {
                _context.Tepisi.Remove(product);
                await _context.SaveChangesAsync();
            }
        }

        private async Task<(bool Success, string Message)> ApplyDirectSaleReplacementAsync(
            Prodaja sale,
            Tepih placeholderProduct,
            Tepih replacementProduct,
            int? customWidth = null,
            int? customLength = null)
        {
            if (!placeholderProduct.CreatedForDirectSale || placeholderProduct.IsLaterProduct)
            {
                return (false, "Zamjena je dozvoljena samo za proizvod kreiran za direktnu prodaju.");
            }

            if (replacementProduct.Disabled || replacementProduct.CreatedForDirectSale)
            {
                return (false, "Izabrani proizvod nije dostupan za zamjenu.");
            }

            int? effectiveWidth = replacementProduct.Width;
            int? effectiveLength = replacementProduct.Length;
            int? consumedLength = null;

            if (replacementProduct.PoMjeri)
            {
                if (!replacementProduct.Width.HasValue || !replacementProduct.Length.HasValue || !customLength.HasValue)
                {
                    return (false, "Za po mjeri proizvod unesite ispravne dimenzije.");
                }

                var remainingWidth = replacementProduct.Width.Value;
                var remainingLength = await GetRemainingPoMjeriLengthAsync(replacementProduct);
                var fixedWidth = remainingWidth;

                if (customLength.Value > remainingLength)
                {
                    return (false, "Unesena dužina ne može biti veća od preostale dužine.");
                }

                var maxAvailableQuantity = PoMjeriHelper.CalculateMaxAvailableQuantity(
                    remainingWidth,
                    remainingLength,
                    fixedWidth,
                    customLength.Value);

                if (maxAvailableQuantity < sale.Quantity)
                {
                    return (false, $"Moguće je naručiti najviše {maxAvailableQuantity} komada za dati proizvod.");
                }

                effectiveWidth = fixedWidth;
                effectiveLength = customLength.Value;
                consumedLength = PoMjeriHelper.CalculateConsumedLengthPerUnit(remainingWidth, fixedWidth, customLength.Value);
            }
            else if (CalculateAvailableQuantity(replacementProduct) < sale.Quantity)
            {
                return (false, $"Nema dovoljno raspoložive količine za proizvod {replacementProduct.Name} ({replacementProduct.ProductNumber}).");
            }

            var targetTotal = ResolveDirectSaleTargetTotal(sale, placeholderProduct);
            var replacementPrice = CalculateReplacementPrice(
                targetTotal,
                replacementProduct.PerM2,
                replacementProduct.PoMjeri,
                effectiveWidth,
                effectiveLength,
                sale.Quantity,
                sale.Rabat);

            sale.TepihId = replacementProduct.Id;
            sale.Price = replacementPrice;
            sale.CustomWidth = replacementProduct.PoMjeri ? effectiveWidth : null;
            sale.CustomLength = replacementProduct.PoMjeri ? effectiveLength : null;
            sale.ConsumedLength = replacementProduct.PoMjeri ? consumedLength : null;
            sale.DirectSaleOriginalTotal = targetTotal;

            if (!replacementProduct.PoMjeri)
            {
                replacementProduct.Quantity -= sale.Quantity;
            }

            await _context.SaveChangesAsync();
            await RemoveDirectSaleProductIfUnusedAsync(placeholderProduct.Id);
            return (true, string.Empty);
        }

        public async Task<IActionResult> Index(
            bool groupByDay = true,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null,
            string? customerFullName = null,
            bool completionReview = false)
        {
            try
            {
                if (!await CanCurrentEmployeeViewSalesAsync())
                {
                    return Forbid();
                }

                var isEmployeeOnly = IsEmployeeOnly();
                var isAdminSalesUser = IsAdminSalesUser();
                var currentUserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                var canViewTotalPrice = !isEmployeeOnly ||
                    (!string.IsNullOrWhiteSpace(currentUserId) && await _context.Users
                        .AsNoTracking()
                        .Where(user => user.Id == currentUserId)
                        .Select(user => user.CanViewGeneralPrices)
                        .FirstOrDefaultAsync());

                var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
                var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
                var selectedCustomerFullName = customerFullName?.Trim();
                DailySalesCompletionReview? completionReviewContext = null;

                if (completionReview)
                {
                    completionReviewContext = isAdminSalesUser && !groupByDay
                        ? GetDailySalesCompletionReview()
                        : null;

                    if (completionReviewContext == null || completionReviewContext.SaleDate.Date != DateTime.Today)
                    {
                        TempData["ErrorMessage"] = GetLocalizedText(
                            "UnableToMarkSalesCompleted",
                            "Unable to mark the selected sales as completed.");
                        return RedirectToAction(nameof(Index), new
                        {
                            groupByDay = true,
                            includeKasmir,
                            includeNagrada,
                            includeUnit,
                            includeM2
                        });
                    }

                    selectedCustomerFullName = completionReviewContext.CustomerFullName;
                }

                var selectedProducts = warehouseFilter
                    .ApplyToProducts(_context.Tepisi.AsNoTracking());
                selectedProducts = ApplyInventoryTypeFilter(
                    selectedProducts,
                    typeFilter.IncludeUnit,
                    typeFilter.IncludeM2);
                var selectedProductIds = selectedProducts
                    .Select(product => product.Id);

                IQueryable<Prodaja> salesQuery = _context.Prodaje
                    .Include(sale => sale.Tepih)
                    .Where(sale => sale.Disabled != true)
                    .AsNoTracking();

                if (completionReviewContext != null)
                {
                    var dayStart = completionReviewContext.SaleDate.Date;
                    var nextDay = dayStart.AddDays(1);
                    var eligibleSaleIds = completionReviewContext.EligibleSaleIds;
                    salesQuery = salesQuery.Where(sale =>
                        sale.VrijemeProdaje >= dayStart &&
                        sale.VrijemeProdaje < nextDay &&
                        eligibleSaleIds.Contains(sale.Id));

                    if (completionReviewContext.EditingCompletionId.HasValue)
                    {
                        var editingCompletionId = completionReviewContext.EditingCompletionId.Value;
                        salesQuery = salesQuery.Where(sale =>
                            sale.DailySalesCompletionId == editingCompletionId ||
                            (sale.DailySalesCompletionId == null &&
                             sale.CustomerFullName == completionReviewContext.CustomerFullName));
                    }
                    else
                    {
                        salesQuery = salesQuery.Where(sale =>
                            sale.CustomerFullName == completionReviewContext.CustomerFullName &&
                            sale.DailySalesCompletionId == null);
                    }
                }
                else
                {
                    salesQuery = salesQuery.Where(sale => selectedProductIds.Contains(sale.TepihId));
                }

                if (!string.IsNullOrWhiteSpace(selectedCustomerFullName) &&
                    completionReviewContext?.EditingCompletionId.HasValue != true)
                {
                    salesQuery = salesQuery.Where(sale => sale.CustomerFullName == selectedCustomerFullName);
                }

                if (isEmployeeOnly)
                {
                    var today = DateTime.Today;
                    var tomorrow = today.AddDays(1);
                    salesQuery = salesQuery.Where(sale =>
                        sale.VrijemeProdaje >= today &&
                        sale.VrijemeProdaje < tomorrow);
                }

                var sales = await salesQuery.ToListAsync();

                var currentDay = DateTime.Today;
                var completionIdsWithSalesOutsideCurrentScope = new HashSet<int>();
                if (isAdminSalesUser && completionReviewContext == null)
                {
                    var visibleCompletionIds = sales
                        .Where(sale =>
                            sale.VrijemeProdaje.Date == currentDay &&
                            sale.DailySalesCompletionId.HasValue)
                        .Select(sale => sale.DailySalesCompletionId!.Value)
                        .Distinct()
                        .ToList();

                    if (visibleCompletionIds.Count > 0)
                    {
                        completionIdsWithSalesOutsideCurrentScope = (await _context.Prodaje
                                .AsNoTracking()
                                .Where(sale =>
                                    !sale.Disabled &&
                                    sale.VrijemeProdaje >= currentDay &&
                                    sale.VrijemeProdaje < currentDay.AddDays(1) &&
                                    sale.DailySalesCompletionId.HasValue &&
                                    visibleCompletionIds.Contains(sale.DailySalesCompletionId.Value) &&
                                    !selectedProductIds.Contains(sale.TepihId))
                                .Select(sale => sale.DailySalesCompletionId!.Value)
                                .Distinct()
                                .ToListAsync())
                            .ToHashSet();
                    }

                    ViewData["SalesIndexCompletedGroups"] = await _context.DailySalesCompletions
                        .AsNoTracking()
                        .Where(completion =>
                            completion.SaleDate == currentDay &&
                            _context.Prodaje.Any(sale =>
                                !sale.Disabled &&
                                sale.DailySalesCompletionId == completion.Id))
                        .OrderByDescending(completion => completion.CompletedUtc)
                        .ToListAsync();
                }

                var query = groupByDay
                    ? sales
                        .Select(sale => new
                        {
                            Sale = sale,
                            CompletionId = sale.VrijemeProdaje.Date == currentDay
                                ? sale.DailySalesCompletionId
                                : null
                        })
                        .GroupBy(entry => new
                        {
                            // A completed block is defined by its marker, not mutable sale fields
                            // such as seller or customer name.
                            CustomerFullName = entry.CompletionId.HasValue
                                ? string.Empty
                                : entry.Sale.CustomerFullName,
                            SaleDate = entry.Sale.VrijemeProdaje.Date,
                            entry.CompletionId
                        })
                        .Select(group => new SummaryViewModel
                        {
                            CustomerFullName = group.First().Sale.CustomerFullName,
                            // Keep the latest sale timestamp for correct day-group ordering.
                            VrijemeProdaje = group.Max(entry => entry.Sale.VrijemeProdaje),
                            SaleDate = group.Key.SaleDate,
                            Prodavac = JoinDistinctValues(group.Select(entry => entry.Sale.Prodavac)),
                            PlannedPaymentType = JoinDistinctValues(group.Select(entry => entry.Sale.PlannedPaymentType)),
                            TotalQuantity = group.Sum(entry => entry.Sale.Quantity),
                            TotalQuantityPerM2 = group
                                .Where(entry => QuantitySplitHelper.IsM2Like(entry.Sale.Tepih.PerM2, entry.Sale.Tepih.PoMjeri))
                                .Sum(entry => entry.Sale.Quantity),
                            TotalQuantityPerUnit = group
                                .Where(entry => !QuantitySplitHelper.IsM2Like(entry.Sale.Tepih.PerM2, entry.Sale.Tepih.PoMjeri))
                                .Sum(entry => entry.Sale.Quantity),
                            M2Total = group.Sum(entry => GetSaleM2Total(entry.Sale.Tepih, entry.Sale) ?? 0m),
                            TotalPrice = canViewTotalPrice
                                ? group.Sum(entry => GetSaleTotalPrice(entry.Sale.Tepih, entry.Sale))
                                : 0m,
                            IsDirectSaleGroup = group.Any(entry => entry.Sale.Tepih.CreatedForDirectSale && !entry.Sale.Tepih.IsLaterProduct),
                            IsGroupedByDay = true,
                            // A marker shared with lines excluded by the current warehouse/type
                            // selection is not yet a completed group for this displayed slice.
                            IsCompleted = group.Key.CompletionId.HasValue &&
                                !completionIdsWithSalesOutsideCurrentScope.Contains(group.Key.CompletionId.Value),
                            CompletionScopeIsolated = !group.Key.CompletionId.HasValue ||
                                !completionIdsWithSalesOutsideCurrentScope.Contains(group.Key.CompletionId.Value),
                            DailySalesCompletionId = group.Key.CompletionId,
                            SaleIds = group.Select(entry => entry.Sale.Id).ToList()
                        })
                        .OrderByDescending(item => item.VrijemeProdaje)
                        .ThenBy(item => item.CustomerFullName, StringComparer.CurrentCultureIgnoreCase)
                        .ToList()
                    : sales
                        .Select(sale => new
                        {
                            Sale = sale,
                            CompletionId = sale.VrijemeProdaje.Date == currentDay
                                ? sale.DailySalesCompletionId
                                : null
                        })
                        .GroupBy(entry => new
                        {
                            CustomerFullName = entry.CompletionId.HasValue
                                ? string.Empty
                                : entry.Sale.CustomerFullName,
                            entry.Sale.VrijemeProdaje,
                            entry.CompletionId
                        })
                        .Select(group => new SummaryViewModel
                        {
                            CustomerFullName = group.First().Sale.CustomerFullName,
                            VrijemeProdaje = group.Key.VrijemeProdaje,
                            SaleDate = group.Key.VrijemeProdaje.Date,
                            Prodavac = JoinDistinctValues(group.Select(entry => entry.Sale.Prodavac)),
                            PlannedPaymentType = JoinDistinctValues(group.Select(entry => entry.Sale.PlannedPaymentType)),
                            TotalQuantity = group.Sum(entry => entry.Sale.Quantity),
                            TotalQuantityPerM2 = group
                                .Where(entry => QuantitySplitHelper.IsM2Like(entry.Sale.Tepih.PerM2, entry.Sale.Tepih.PoMjeri))
                                .Sum(entry => entry.Sale.Quantity),
                            TotalQuantityPerUnit = group
                                .Where(entry => !QuantitySplitHelper.IsM2Like(entry.Sale.Tepih.PerM2, entry.Sale.Tepih.PoMjeri))
                                .Sum(entry => entry.Sale.Quantity),
                            M2Total = group.Sum(entry => GetSaleM2Total(entry.Sale.Tepih, entry.Sale) ?? 0m),
                            TotalPrice = canViewTotalPrice
                                ? group.Sum(entry => GetSaleTotalPrice(entry.Sale.Tepih, entry.Sale))
                                : 0m,
                            IsDirectSaleGroup = group.Any(entry => entry.Sale.Tepih.CreatedForDirectSale && !entry.Sale.Tepih.IsLaterProduct),
                            IsGroupedByDay = false,
                            IsCompleted = group.Key.CompletionId.HasValue &&
                                !completionIdsWithSalesOutsideCurrentScope.Contains(group.Key.CompletionId.Value),
                            CompletionScopeIsolated = !group.Key.CompletionId.HasValue ||
                                !completionIdsWithSalesOutsideCurrentScope.Contains(group.Key.CompletionId.Value),
                            DailySalesCompletionId = group.Key.CompletionId,
                            SaleIds = group.Select(entry => entry.Sale.Id).ToList()
                        })
                        .OrderByDescending(item => item.VrijemeProdaje)
                        .ToList();

                var salesIndexRefundsJson = "[]";
                if (canViewTotalPrice && completionReviewContext == null)
                {
                    IQueryable<CustomerProductRefund> refundsQuery = _context.CustomerProductRefunds
                        .AsNoTracking();

                    if (!string.IsNullOrWhiteSpace(selectedCustomerFullName))
                    {
                        refundsQuery = refundsQuery.Where(refund =>
                            refund.CustomerFullName.Trim() == selectedCustomerFullName);
                    }

                    if (isEmployeeOnly)
                    {
                        var today = DateTime.Today;
                        var tomorrow = today.AddDays(1);
                        refundsQuery = refundsQuery.Where(refund =>
                            refund.ReturnedAt >= today && refund.ReturnedAt < tomorrow);
                    }

                    if (warehouseFilter.IncludeKasmir != warehouseFilter.IncludeNagrada)
                    {
                        var warehouse = warehouseFilter.IncludeKasmir
                            ? Tepih.KasmirWarehouseValue
                            : Tepih.NagradaWarehouseValue;
                        refundsQuery = refundsQuery.Where(refund => refund.Warehouse == warehouse);
                    }
                    else if (!warehouseFilter.IncludeKasmir)
                    {
                        refundsQuery = refundsQuery.Where(refund =>
                            refund.Warehouse == null || refund.Warehouse == string.Empty);
                    }

                    if (typeFilter.IncludeM2 != typeFilter.IncludeUnit)
                    {
                        refundsQuery = typeFilter.IncludeM2
                            ? refundsQuery.Where(refund => refund.PerM2 || refund.PoMjeri)
                            : refundsQuery.Where(refund => !refund.PerM2 && !refund.PoMjeri);
                    }

                    var refunds = await refundsQuery
                        .Select(refund => new
                        {
                            refund.CustomerFullName,
                            refund.ReturnedAt,
                            refund.RefundAmount
                        })
                        .ToListAsync();
                    salesIndexRefundsJson = JsonConvert.SerializeObject(
                        refunds.Select(refund => new
                        {
                            customerFullName = refund.CustomerFullName,
                            saleDate = refund.ReturnedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            amount = refund.RefundAmount
                        }),
                        new JsonSerializerSettings
                        {
                            StringEscapeHandling = StringEscapeHandling.EscapeHtml
                        });
                }

                var referer = $"{Request.Scheme}://{Request.Host}{Request.Path}{Request.QueryString}";
                ViewBag.ReturnFromDetails = referer;
                ViewBag.IsGroupedByDay = groupByDay;
                ViewBag.SalesIndexHeading = groupByDay
                    ? Inventar.Resources.Resource.SalesByDay
                    : Inventar.Resources.Resource.SalesGrouped;
                ViewBag.ToggleGroupingText = GetLocalizedToggleText(groupByDay);
                ViewData["SalesIndexIncludeKasmir"] = warehouseFilter.IncludeKasmir;
                ViewData["SalesIndexIncludeNagrada"] = warehouseFilter.IncludeNagrada;
                ViewData["SalesIndexIncludeUnit"] = typeFilter.IncludeUnit;
                ViewData["SalesIndexIncludeM2"] = typeFilter.IncludeM2;
                ViewData["SalesIndexCustomerFullName"] = selectedCustomerFullName;
                ViewData["SalesIndexIsEmployee"] = isEmployeeOnly;
                ViewData["SalesIndexCanViewTotalPrice"] = canViewTotalPrice;
                ViewData["SalesIndexIsAdmin"] = isAdminSalesUser;
                ViewData["SalesIndexCompletionReview"] = completionReviewContext != null;
                ViewData["SalesIndexCompletionReviewCustomer"] = completionReviewContext?.CustomerFullName;
                ViewData["SalesIndexCompletionReviewSelectedSaleIds"] = completionReviewContext?.EditingCompletionId.HasValue == true
                    ? sales.Where(sale => sale.DailySalesCompletionId == completionReviewContext.EditingCompletionId.Value)
                        .Select(sale => sale.Id)
                        .ToList()
                    : sales.Select(sale => sale.Id).ToList();
                ViewData["SalesIndexCompletionReviewAllowsEmptySelection"] =
                    completionReviewContext?.EditingCompletionId.HasValue == true;
                ViewData["SalesIndexRefundsJson"] = salesIndexRefundsJson;
                if (!isEmployeeOnly)
                {
                    var customerNames = await _context.Prodaje
                        .AsNoTracking()
                        .Where(sale => !sale.Disabled && !string.IsNullOrWhiteSpace(sale.CustomerFullName))
                        .Select(sale => sale.CustomerFullName!.Trim())
                        .ToListAsync();
                    ViewBag.CustomerNames = customerNames
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
                }

                return View(query);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Index: Error loading grouped sales");
                ModelState.AddModelError("", "Došlo je do greške prilikom učitavanja podataka.");
                return StatusCode(500, "An error occurred while loading data! Please try again.");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateDailySalesCompletions(
            List<int>? candidateSaleIds = null,
            List<int>? selectedSaleIds = null,
            bool groupByDay = true,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null,
            string? customerFullName = null)
        {
            if (!IsAdminSalesUser())
            {
                return Forbid();
            }

            var candidateIds = (candidateSaleIds ?? new List<int>())
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            var selectedIds = (selectedSaleIds ?? new List<int>())
                .Where(id => id > 0)
                .Distinct()
                .ToHashSet();

            if (candidateIds.Count == 0 || !selectedIds.All(candidateIds.Contains))
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "SalesChangedRestartCompletion",
                    "Sales changed while this completion was being reviewed. Please start again.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2,
                    customerFullName
                });
            }

            var dayStart = DateTime.Today;
            var nextDay = dayStart.AddDays(1);
            // Completion can be applied to a warehouse/type slice of a customer's daily sales.
            // Rebuild the same product scope used by Index so posted IDs cannot expand that slice.
            var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            var selectedProducts = warehouseFilter.ApplyToProducts(_context.Tepisi.AsNoTracking());
            selectedProducts = ApplyInventoryTypeFilter(
                selectedProducts,
                typeFilter.IncludeUnit,
                typeFilter.IncludeM2);
            var selectedProductIds = selectedProducts.Select(product => product.Id);
            var candidateSales = await _context.Prodaje
                .Where(sale =>
                    !sale.Disabled &&
                    sale.VrijemeProdaje >= dayStart &&
                    sale.VrijemeProdaje < nextDay &&
                    selectedProductIds.Contains(sale.TepihId) &&
                    candidateIds.Contains(sale.Id))
                .ToListAsync();

            // The page can be stale when another user adds, removes, or changes a sale.
            // Refuse the whole update instead of applying a partial completion selection.
            if (candidateSales.Count != candidateIds.Count)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "SalesChangedRestartCompletion",
                    "Sales changed while this completion was being reviewed. Please start again.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2,
                    customerFullName
                });
            }

            var affectedCompletionIds = candidateSales
                .Where(sale => sale.DailySalesCompletionId.HasValue)
                .Select(sale => sale.DailySalesCompletionId!.Value)
                .Distinct()
                .ToList();
            var affectedCompletions = affectedCompletionIds.Count == 0
                ? new List<DailySalesCompletion>()
                : await _context.DailySalesCompletions
                    .Where(completion => affectedCompletionIds.Contains(completion.Id))
                    .ToListAsync();
            var affectedCompletionSales = affectedCompletionIds.Count == 0
                ? new List<Prodaja>()
                : await _context.Prodaje
                    .Where(sale =>
                        !sale.Disabled &&
                        sale.VrijemeProdaje >= dayStart &&
                        sale.VrijemeProdaje < nextDay &&
                        sale.DailySalesCompletionId.HasValue &&
                        affectedCompletionIds.Contains(sale.DailySalesCompletionId.Value))
                    .ToListAsync();

            foreach (var completionId in affectedCompletionIds)
            {
                var selectedSaleIdsForCompletion = candidateSales
                    .Where(sale =>
                        sale.DailySalesCompletionId == completionId &&
                        selectedIds.Contains(sale.Id))
                    .Select(sale => sale.Id)
                    .ToHashSet();

                if (selectedSaleIdsForCompletion.Count > 0)
                {
                    // Keeping a filtered slice selected means it becomes the whole completed
                    // slice. Detach every other line from this marker, including lines hidden
                    // by the current warehouse/type filters.
                    foreach (var sale in affectedCompletionSales.Where(sale =>
                                 sale.DailySalesCompletionId == completionId &&
                                 !selectedSaleIdsForCompletion.Contains(sale.Id)))
                    {
                        SetDailySalesCompletionMembership(sale, null);
                    }
                }
                else
                {
                    // Removing a lock from the filtered Index view must leave unrelated
                    // warehouse/type lines in the same completed marker untouched.
                    foreach (var sale in candidateSales.Where(sale =>
                                 sale.DailySalesCompletionId == completionId))
                    {
                        SetDailySalesCompletionMembership(sale, null);
                    }
                }
            }

            var selectedUncompletedCandidates = candidateSales
                .Where(sale => !sale.DailySalesCompletionId.HasValue && selectedIds.Contains(sale.Id))
                .ToList();
            var pendingCompletionAssignments = new List<(DailySalesCompletion Completion, List<Prodaja> Sales)>();

            if (groupByDay)
            {
                foreach (var customerSales in selectedUncompletedCandidates
                             .GroupBy(sale => sale.CustomerFullName, StringComparer.OrdinalIgnoreCase))
                {
                    var customerName = customerSales.First().CustomerFullName;
                    // Do not expand a grouped completion to all of this customer's daily sales.
                    // The selected rows can intentionally be only Nagrada, only unit products,
                    // or any other combination of the active warehouse/type filters.
                    var salesToComplete = customerSales.ToList();

                    if (salesToComplete.Count == 0)
                    {
                        continue;
                    }

                    var completion = new DailySalesCompletion
                    {
                        CustomerFullName = customerName,
                        SaleDate = dayStart,
                        CompletedThroughSaleId = salesToComplete.Max(sale => sale.Id),
                        CompletedUtc = DateTime.UtcNow
                    };
                    _context.DailySalesCompletions.Add(completion);
                    pendingCompletionAssignments.Add((completion, salesToComplete));
                }
            }
            else
            {
                foreach (var customerSales in selectedUncompletedCandidates
                             .GroupBy(sale => sale.CustomerFullName, StringComparer.OrdinalIgnoreCase))
                {
                    var customerName = customerSales.First().CustomerFullName;
                    // A timestamp can contain lines from more than one warehouse/type. Keep
                    // the completion limited to the filtered rows posted from the Index table.
                    var salesToComplete = customerSales.ToList();

                    if (salesToComplete.Count == 0)
                    {
                        continue;
                    }

                    var completion = new DailySalesCompletion
                    {
                        CustomerFullName = customerName,
                        SaleDate = dayStart,
                        CompletedThroughSaleId = salesToComplete.Max(sale => sale.Id),
                        CompletedUtc = DateTime.UtcNow
                    };
                    _context.DailySalesCompletions.Add(completion);
                    pendingCompletionAssignments.Add((completion, salesToComplete));
                }
            }

            foreach (var completion in affectedCompletions)
            {
                if (!affectedCompletionSales.Any(sale => sale.DailySalesCompletionId == completion.Id))
                {
                    _context.DailySalesCompletions.Remove(completion);
                }
            }

            // Persist new markers first so SQL Server assigns their identities. Assigning the
            // foreign key afterward keeps existing sale rows in Modified state rather than
            // incorrectly re-inserting them as new Prodaja records.
            await _context.SaveChangesAsync();
            if (pendingCompletionAssignments.Count > 0)
            {
                foreach (var (completion, salesToComplete) in pendingCompletionAssignments)
                {
                    foreach (var sale in salesToComplete)
                    {
                        SetDailySalesCompletionMembership(sale, completion.Id);
                    }
                }

                await _context.SaveChangesAsync();
            }
            TempData["SuccessMessage"] = GetLocalizedText(
                "SalesCompletionUpdated",
                "Completed sales were updated successfully.");

            return RedirectToAction(nameof(Index), new
            {
                groupByDay,
                includeKasmir,
                includeNagrada,
                includeUnit,
                includeM2,
                customerFullName
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleDetailsDailySalesCompletion(
            string? customer,
            DateTime? saleTime,
            DateTime? saleDate,
            bool groupByDay,
            int? dailySalesCompletionId,
            bool splitDailyCompletionGroup,
            string? returnFromDetails,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null)
        {
            if (!IsAdminSalesUser())
            {
                return Forbid();
            }

            var normalizedCustomer = customer?.Trim();
            var displayMoment = groupByDay ? saleDate?.Date : saleTime;
            if (string.IsNullOrWhiteSpace(normalizedCustomer) ||
                !displayMoment.HasValue ||
                displayMoment.Value.Date != DateTime.Today)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "UnableToMarkSalesCompleted",
                    "Unable to mark the selected sales as completed.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            IActionResult RedirectToDetails(int? completionId) =>
                RedirectToAction(nameof(Details), new
                {
                    customer = normalizedCustomer,
                    saleTime = groupByDay ? null : saleTime,
                    saleDate = groupByDay ? saleDate : null,
                    groupByDay,
                    returnFromDetails,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2,
                    dailySalesCompletionId = completionId,
                    splitDailyCompletionGroup = groupByDay || splitDailyCompletionGroup
                });

            var dayStart = displayMoment.Value.Date;
            var nextDay = dayStart.AddDays(1);
            // Match the Details checkboxes when marking or removing completion. A completion
            // may intentionally cover only one warehouse and/or one product type.
            var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            var selectedProducts = warehouseFilter.ApplyToProducts(_context.Tepisi.AsNoTracking());
            selectedProducts = ApplyInventoryTypeFilter(
                selectedProducts,
                typeFilter.IncludeUnit,
                typeFilter.IncludeM2);
            var selectedProductIds = selectedProducts.Select(product => product.Id);
            var displayedSalesQuery = _context.Prodaje.Where(sale =>
                !sale.Disabled &&
                !sale.IsReservation &&
                sale.CustomerFullName == normalizedCustomer &&
                sale.VrijemeProdaje >= dayStart &&
                sale.VrijemeProdaje < nextDay &&
                selectedProductIds.Contains(sale.TepihId));

            if (groupByDay)
            {
                displayedSalesQuery = dailySalesCompletionId.HasValue
                    ? displayedSalesQuery.Where(sale => sale.DailySalesCompletionId == dailySalesCompletionId.Value)
                    : displayedSalesQuery.Where(sale => sale.DailySalesCompletionId == null);
            }
            else
            {
                displayedSalesQuery = displayedSalesQuery.Where(sale => sale.VrijemeProdaje == saleTime!.Value);
            }

            var displayedSales = await displayedSalesQuery.ToListAsync();
            var displayedCompletionIds = displayedSales
                .Select(sale => sale.DailySalesCompletionId)
                .Distinct()
                .ToList();
            if (displayedSales.Count == 0 || displayedCompletionIds.Count != 1)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "SalesChangedRestartCompletion",
                    "Sales changed while this completion was being reviewed. Please start again.");
                return RedirectToDetails(dailySalesCompletionId);
            }

            var displayedCompletionId = displayedCompletionIds[0];
            if (displayedCompletionId.HasValue)
            {
                foreach (var sale in displayedSales)
                {
                    sale.DailySalesCompletionId = null;
                }

                var displayedSaleIds = displayedSales.Select(sale => sale.Id).ToList();
                var completionStillInUse = await _context.Prodaje.AnyAsync(sale =>
                    !sale.Disabled &&
                    sale.DailySalesCompletionId == displayedCompletionId.Value &&
                    !displayedSaleIds.Contains(sale.Id));
                if (!completionStillInUse)
                {
                    var completion = await _context.DailySalesCompletions
                        .FirstOrDefaultAsync(item => item.Id == displayedCompletionId.Value);
                    if (completion != null)
                    {
                        _context.DailySalesCompletions.Remove(completion);
                    }
                }

                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = GetLocalizedText(
                    "SalesCompletionUpdated",
                    "Completed sales were updated successfully.");
                return RedirectToDetails(null);
            }

            if (displayedSales.Count == 0)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "SalesChangedRestartCompletion",
                    "Sales changed while this completion was being reviewed. Please start again.");
                return RedirectToDetails(null);
            }

            var completionToAdd = new DailySalesCompletion
            {
                CustomerFullName = normalizedCustomer,
                SaleDate = dayStart,
                CompletedThroughSaleId = displayedSales.Max(sale => sale.Id),
                CompletedUtc = DateTime.UtcNow
            };
            _context.DailySalesCompletions.Add(completionToAdd);
            foreach (var sale in displayedSales)
            {
                sale.DailySalesCompletion = completionToAdd;
            }

            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = GetLocalizedText(
                "SalesCompletionUpdated",
                "Completed sales were updated successfully.");
            return RedirectToDetails(completionToAdd.Id);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> StartDailySalesCompletion(
            string? customer,
            DateTime? saleDate,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null)
        {
            if (!IsAdminSalesUser())
            {
                return Forbid();
            }

            var normalizedCustomer = customer?.Trim();
            if (string.IsNullOrWhiteSpace(normalizedCustomer) ||
                !saleDate.HasValue ||
                saleDate.Value.Date != DateTime.Today)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "SelectOneCustomerToMarkCompleted",
                    "Select one customer before confirming completion.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            var dayStart = DateTime.Today;
            var nextDay = dayStart.AddDays(1);
            var eligibleSaleIds = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName == normalizedCustomer &&
                    sale.VrijemeProdaje >= dayStart &&
                    sale.VrijemeProdaje < nextDay &&
                    sale.DailySalesCompletionId == null)
                .Select(sale => sale.Id)
                .ToListAsync();

            if (eligibleSaleIds.Count == 0)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "UnableToMarkSalesCompleted",
                    "Unable to mark the selected sales as completed.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            HttpContext.Session.SetString(
                DailySalesCompletionReviewSessionKey,
                JsonConvert.SerializeObject(new DailySalesCompletionReview
                {
                    CustomerFullName = normalizedCustomer,
                    SaleDate = dayStart,
                    StartAfterSaleId = 0,
                    CompletedThroughSaleId = eligibleSaleIds.Max(),
                    EligibleSaleIds = eligibleSaleIds
                }));

            return RedirectToAction(nameof(Index), new
            {
                groupByDay = false,
                includeKasmir,
                includeNagrada,
                includeUnit,
                includeM2,
                customerFullName = normalizedCustomer,
                completionReview = true
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> StartDailySalesCompletionEdit(
            int completionId,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null)
        {
            if (!IsAdminSalesUser())
            {
                return Forbid();
            }

            var completion = await _context.DailySalesCompletions
                .AsNoTracking()
                .FirstOrDefaultAsync(item =>
                    item.Id == completionId &&
                    item.SaleDate == DateTime.Today);

            if (completion == null)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "UnableToMarkSalesCompleted",
                    "Unable to mark the selected sales as completed.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            var dayStart = completion.SaleDate.Date;
            var nextDay = dayStart.AddDays(1);
            var eligibleSaleIds = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    sale.VrijemeProdaje >= dayStart &&
                    sale.VrijemeProdaje < nextDay &&
                    (sale.DailySalesCompletionId == completion.Id ||
                     (sale.DailySalesCompletionId == null &&
                      sale.CustomerFullName == completion.CustomerFullName)))
                .Select(sale => sale.Id)
                .ToListAsync();

            if (eligibleSaleIds.Count == 0)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "UnableToMarkSalesCompleted",
                    "Unable to mark the selected sales as completed.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            HttpContext.Session.SetString(
                DailySalesCompletionReviewSessionKey,
                JsonConvert.SerializeObject(new DailySalesCompletionReview
                {
                    CustomerFullName = completion.CustomerFullName,
                    SaleDate = dayStart,
                    CompletedThroughSaleId = eligibleSaleIds.Max(),
                    EditingCompletionId = completion.Id,
                    EligibleSaleIds = eligibleSaleIds
                }));

            return RedirectToAction(nameof(Index), new
            {
                groupByDay = false,
                includeKasmir,
                includeNagrada,
                includeUnit,
                includeM2,
                customerFullName = completion.CustomerFullName,
                completionReview = true
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmDailySalesCompletion(
            List<int>? selectedSaleIds = null,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null)
        {
            if (!IsAdminSalesUser())
            {
                return Forbid();
            }

            var review = GetDailySalesCompletionReview();
            if (review == null || review.SaleDate.Date != DateTime.Today)
            {
                TempData["ErrorMessage"] = GetLocalizedText(
                    "UnableToMarkSalesCompleted",
                    "Unable to mark the selected sales as completed.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            var selectedIds = (selectedSaleIds ?? new List<int>())
                .Where(id => id > 0)
                .Distinct()
                .ToList();
            var isEditingCompletion = review.EditingCompletionId.HasValue;
            if ((!isEditingCompletion && selectedIds.Count == 0) ||
                !selectedIds.All(id => review.EligibleSaleIds.Contains(id)))
            {
                HttpContext.Session.Remove(DailySalesCompletionReviewSessionKey);
                TempData["ErrorMessage"] = GetLocalizedText(
                    "SalesChangedRestartCompletion",
                    "Sales changed while this completion was being reviewed. Please start again.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            var dayStart = review.SaleDate.Date;
            var nextDay = dayStart.AddDays(1);

            if (isEditingCompletion)
            {
                var existingCompletion = await _context.DailySalesCompletions
                    .FirstOrDefaultAsync(item =>
                        item.Id == review.EditingCompletionId.Value &&
                        item.SaleDate == dayStart);
                var candidateSales = await _context.Prodaje
                    .Where(sale =>
                        !sale.Disabled &&
                        sale.VrijemeProdaje >= dayStart &&
                        sale.VrijemeProdaje < nextDay &&
                        review.EligibleSaleIds.Contains(sale.Id) &&
                        (sale.DailySalesCompletionId == review.EditingCompletionId.Value ||
                         (sale.DailySalesCompletionId == null &&
                          sale.CustomerFullName == review.CustomerFullName)))
                    .ToListAsync();

                if (existingCompletion == null || candidateSales.Count != review.EligibleSaleIds.Count)
                {
                    HttpContext.Session.Remove(DailySalesCompletionReviewSessionKey);
                    TempData["ErrorMessage"] = GetLocalizedText(
                        "SalesChangedRestartCompletion",
                        "Sales changed while this completion was being reviewed. Please start again.");
                    return RedirectToAction(nameof(Index), new
                    {
                        groupByDay = true,
                        includeKasmir,
                        includeNagrada,
                        includeUnit,
                        includeM2
                    });
                }

                foreach (var sale in candidateSales)
                {
                    sale.DailySalesCompletionId = selectedIds.Contains(sale.Id)
                        ? existingCompletion.Id
                        : null;
                }

                if (selectedIds.Count == 0)
                {
                    _context.DailySalesCompletions.Remove(existingCompletion);
                }
                else
                {
                    existingCompletion.CompletedThroughSaleId = selectedIds.Max();
                    existingCompletion.CompletedUtc = DateTime.UtcNow;
                }
                await _context.SaveChangesAsync();
                HttpContext.Session.Remove(DailySalesCompletionReviewSessionKey);
                TempData["SuccessMessage"] = GetLocalizedText(
                    "SalesCompletionUpdated",
                    "Completed sales were updated successfully.");

                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            var selectedSales = await _context.Prodaje
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName == review.CustomerFullName &&
                    sale.VrijemeProdaje >= dayStart &&
                    sale.VrijemeProdaje < nextDay &&
                    sale.DailySalesCompletionId == null &&
                    selectedIds.Contains(sale.Id))
                .ToListAsync();

            if (selectedSales.Count != selectedIds.Count)
            {
                HttpContext.Session.Remove(DailySalesCompletionReviewSessionKey);
                TempData["ErrorMessage"] = GetLocalizedText(
                    "SalesChangedRestartCompletion",
                    "Sales changed while this completion was being reviewed. Please start again.");
                return RedirectToAction(nameof(Index), new
                {
                    groupByDay = true,
                    includeKasmir,
                    includeNagrada,
                    includeUnit,
                    includeM2
                });
            }

            var completion = new DailySalesCompletion
            {
                CustomerFullName = review.CustomerFullName,
                SaleDate = review.SaleDate.Date,
                CompletedThroughSaleId = selectedIds.Max(),
                CompletedUtc = DateTime.UtcNow
            };
            _context.DailySalesCompletions.Add(completion);
            foreach (var sale in selectedSales)
            {
                sale.DailySalesCompletion = completion;
            }
            await _context.SaveChangesAsync();
            HttpContext.Session.Remove(DailySalesCompletionReviewSessionKey);
            TempData["SuccessMessage"] = GetLocalizedText(
                "SalesMarkedCompleted",
                "Sales were marked as completed successfully.");

            return RedirectToAction(nameof(Index), new
            {
                groupByDay = true,
                includeKasmir,
                includeNagrada,
                includeUnit,
                includeM2
            });
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Returns()
        {
            var returns = await _context.CustomerProductReturns
                .AsNoTracking()
                .OrderByDescending(returnRecord => returnRecord.ReturnedAt)
                .ThenByDescending(returnRecord => returnRecord.Id)
                .ToListAsync();

            return View(returns);
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ReturnDetails(int id)
        {
            var returnRecord = await _context.CustomerProductReturns
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == id);
            if (returnRecord == null)
            {
                return NotFound();
            }

            return View(returnRecord);
        }

        [HttpGet]
        public async Task<IActionResult> Reservations(
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null)
        {
            if (!await CanCurrentEmployeeViewSalesAsync())
            {
                return Forbid();
            }

            try
            {
                var isEmployeeOnly = IsEmployeeOnly();
                var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                var canViewTotalPrice = !isEmployeeOnly ||
                    (!string.IsNullOrWhiteSpace(currentUserId) && await _context.Users
                        .AsNoTracking()
                        .Where(user => user.Id == currentUserId)
                        .Select(user => user.CanViewGeneralPrices)
                        .FirstOrDefaultAsync());
                var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
                var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
                var selectedProducts = ApplyInventoryTypeFilter(
                    warehouseFilter.ApplyToProducts(_context.Tepisi.AsNoTracking()),
                    typeFilter.IncludeUnit,
                    typeFilter.IncludeM2);
                var selectedProductIds = selectedProducts.Select(product => product.Id);

                IQueryable<Prodaja> reservationsQuery = _context.Prodaje
                    .IgnoreQueryFilters()
                    .Include(reservation => reservation.Tepih)
                    .Where(reservation =>
                        !reservation.Disabled &&
                        reservation.IsReservation &&
                        selectedProductIds.Contains(reservation.TepihId))
                    .AsNoTracking();

                if (isEmployeeOnly)
                {
                    var today = DateTime.Today;
                    var tomorrow = today.AddDays(1);
                    reservationsQuery = reservationsQuery.Where(reservation =>
                        reservation.VrijemeProdaje >= today &&
                        reservation.VrijemeProdaje < tomorrow);
                }

                var reservations = await reservationsQuery.ToListAsync();

                var summaries = reservations
                    .GroupBy(reservation => new
                    {
                        reservation.CustomerFullName,
                        reservation.VrijemeProdaje
                    })
                    .Select(group => new SummaryViewModel
                    {
                        CustomerFullName = group.Key.CustomerFullName,
                        VrijemeProdaje = group.Key.VrijemeProdaje,
                        SaleDate = group.Key.VrijemeProdaje.Date,
                        Prodavac = JoinDistinctValues(group.Select(entry => entry.Prodavac)),
                        PlannedPaymentType = JoinDistinctValues(group.Select(entry => entry.PlannedPaymentType)),
                        TotalQuantity = group.Sum(entry => entry.Quantity),
                        TotalQuantityPerM2 = group
                            .Where(entry => QuantitySplitHelper.IsM2Like(entry.Tepih.PerM2, entry.Tepih.PoMjeri))
                            .Sum(entry => entry.Quantity),
                        TotalQuantityPerUnit = group
                            .Where(entry => !QuantitySplitHelper.IsM2Like(entry.Tepih.PerM2, entry.Tepih.PoMjeri))
                            .Sum(entry => entry.Quantity),
                        M2Total = group.Sum(entry => GetSaleM2Total(entry.Tepih, entry) ?? 0m),
                        TotalPrice = canViewTotalPrice
                            ? group.Sum(entry => GetSaleTotalPrice(entry.Tepih, entry))
                            : 0m,
                        IsDirectSaleGroup = group.Any(entry => entry.Tepih.CreatedForDirectSale && !entry.Tepih.IsLaterProduct),
                        IsGroupedByDay = false
                    })
                    .OrderByDescending(item => item.VrijemeProdaje)
                    .ToList();

                ViewBag.ReturnFromDetails = $"{Request.Scheme}://{Request.Host}{Request.Path}{Request.QueryString}";
                ViewData["ReservationsIncludeKasmir"] = warehouseFilter.IncludeKasmir;
                ViewData["ReservationsIncludeNagrada"] = warehouseFilter.IncludeNagrada;
                ViewData["ReservationsIncludeUnit"] = typeFilter.IncludeUnit;
                ViewData["ReservationsIncludeM2"] = typeFilter.IncludeM2;
                ViewData["ReservationsIsEmployee"] = isEmployeeOnly;
                ViewData["ReservationsCanViewTotalPrice"] = canViewTotalPrice;
                return View(summaries);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Reservations: Error loading reservations.");
                return StatusCode(500, "An error occurred while loading reservations.");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateGroupedSaleCustomerFullName(
            string? currentCustomerFullName,
            string? updatedCustomerFullName,
            bool groupByDay,
            DateTime? saleDate,
            DateTime? saleTime,
            string? returnUrl)
        {
            var currentName = TextEncodingHelper.NormalizeInput(currentCustomerFullName);
            var updatedName = TextEncodingHelper.NormalizeInput(updatedCustomerFullName)?.ToUpperInvariant();

            if (string.IsNullOrWhiteSpace(currentName) || string.IsNullOrWhiteSpace(updatedName))
            {
                TempData["ErrorMessage"] = GetLocalizedText("BuyerNameRequired", "Buyer name is required.");
                return RedirectToSalesIndex(returnUrl);
            }

            if (updatedName.Length > 50)
            {
                TempData["ErrorMessage"] = GetLocalizedText("BuyerNameTooLong", "Buyer name cannot be longer than 50 characters.");
                return RedirectToSalesIndex(returnUrl);
            }

            var updatedNameExists = await _context.Prodaje
                .AsNoTracking()
                .AnyAsync(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == updatedName);
            if (!updatedNameExists)
            {
                TempData["ErrorMessage"] = GetLocalizedText("CustomerNameNotFound", "Customer was not found.");
                return RedirectToSalesIndex(returnUrl);
            }

            if ((groupByDay && !saleDate.HasValue) || (!groupByDay && !saleTime.HasValue))
            {
                TempData["ErrorMessage"] = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.");
                return RedirectToSalesIndex(returnUrl);
            }

            var currentNameKey = currentName.ToUpperInvariant();
            var salesInGroup = _context.Prodaje
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == currentNameKey);

            if (groupByDay)
            {
                var dayStart = saleDate!.Value.Date;
                var dayEnd = dayStart.AddDays(1);
                salesInGroup = salesInGroup.Where(sale =>
                    sale.VrijemeProdaje >= dayStart &&
                    sale.VrijemeProdaje < dayEnd);
            }
            else
            {
                salesInGroup = salesInGroup.Where(sale => sale.VrijemeProdaje == saleTime!.Value);
            }

            try
            {
                var salesToUpdate = await salesInGroup.ToListAsync();

                if (salesToUpdate.Count == 0)
                {
                    TempData["ErrorMessage"] = GetLocalizedText("CustomerNameNotFound", "Customer was not found.");
                    return RedirectToSalesIndex(returnUrl);
                }

                foreach (var sale in salesToUpdate)
                {
                    sale.CustomerFullName = updatedName;
                }

                await _context.SaveChangesAsync();

                // Clients List is built from active sales, so this renamed group appears there automatically.
                TempData["SuccessMessage"] = GetLocalizedText("CustomerNameUpdated", "Customer name updated.");
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Could not update customer name from {CurrentCustomerName} to {UpdatedCustomerName} for a sales group.",
                    currentName,
                    updatedName);
                TempData["ErrorMessage"] = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.");
            }

            return RedirectToSalesIndex(returnUrl);
        }

        public IActionResult AllSales(
            string? customerFullName,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null)
        {
            try
            {
                var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
                var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
                var selectedCustomerFullName = customerFullName?.Trim();
                var referer = Request.Scheme.ToString() + "://" + Request.Host.Value.ToString() + Request.Path.Value.ToString() + Request.QueryString.Value.ToString();
                ViewBag.ReturnUrl = referer;
                ViewData["AllSalesCustomerFullName"] = selectedCustomerFullName;
                ViewData["AllSalesIncludeKasmir"] = warehouseFilter.IncludeKasmir;
                ViewData["AllSalesIncludeNagrada"] = warehouseFilter.IncludeNagrada;
                ViewData["AllSalesIncludeUnit"] = typeFilter.IncludeUnit;
                ViewData["AllSalesIncludeM2"] = typeFilter.IncludeM2;
                return View(Enumerable.Empty<ProdajaViewModel>());
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - AllSales: Error loading all sales");
                ModelState.AddModelError("", "Došlo je do greške prilikom učitavanja podataka.");
                return StatusCode(500, "An error occurred while loading data! Please try again.");
            }
        }

        [HttpGet]
        public async Task<IActionResult> AllSalesTableData([FromQuery] AllSalesTableRequestViewModel request)
        {
            try
            {
                var hideIdColumn = User.IsInRole("admin") || User.IsInRole("superadmin");
                var showDiscountedPriceColumn = hideIdColumn;
                var selectedCustomerFullName = request.CustomerFullName?.Trim();
                var salesQuery = _context.Prodaje
                    .Include(sale => sale.DzakAllocations)
                    .Include(sale => sale.Tepih)
                    .Where(sale => sale.Disabled != true)
                    .AsNoTracking()
                    .AsQueryable();

                if (!string.IsNullOrWhiteSpace(selectedCustomerFullName))
                {
                    salesQuery = salesQuery.Where(sale =>
                        sale.CustomerFullName != null && sale.CustomerFullName.Trim() == selectedCustomerFullName);
                }

                var sales = await salesQuery.ToListAsync();
                var recordsTotal = sales.Count;
                var rows = sales
                    .Where(sale => sale.Tepih != null)
                    .Select(MapAllSalesRow)
                    .Where(row =>
                        MatchesAllSalesWarehouseFilter(row.Warehouse, request.IncludeKasmir, request.IncludeNagrada) &&
                        MatchesAllSalesTypeFilter(row, request.IncludeUnit, request.IncludeM2) &&
                        (!request.ShowTemporaryOnly || row.IsDirectSaleProduct) &&
                        (!request.MinDate.HasValue || row.VrijemeProdaje >= request.MinDate.Value.Date) &&
                        (!request.MaxDate.HasValue || row.VrijemeProdaje < request.MaxDate.Value.Date.AddDays(1)) &&
                        MatchesAllSalesFilter(row.Id.ToString(CultureInfo.InvariantCulture), request.FilterId) &&
                        MatchesAllSalesFilter(row.ProductNumber, request.FilterProductNumber) &&
                        MatchesAllSalesFilter(row.Name, request.FilterName) &&
                        MatchesAllSalesFilter(row.Model, request.FilterModel) &&
                        MatchesAllSalesFilter(row.Color, request.FilterColor) &&
                        MatchesAllSalesFilter(FormatSize(row.Width, row.Length), request.FilterSize) &&
                        MatchesAllSalesFilter(DecimalPrecision.Format(row.M2PerUnit ?? 0m), request.FilterM2) &&
                        MatchesAllSalesFilter(DecimalPrecision.Format(row.M2Total ?? 0m), request.FilterM2Total) &&
                        MatchesAllSalesFilter(row.Quantity.ToString(CultureInfo.InvariantCulture), request.FilterQuantity) &&
                        MatchesAllSalesFilter($"{row.Price:0.00} €", request.FilterPrice) &&
                        MatchesAllSalesFilter(DecimalPrecision.Format(row.Rabat ?? 0m), request.FilterRabat) &&
                        MatchesAllSalesFilter(DecimalPrecision.Format(DecimalPrecision.Round(row.Price * (1m - (row.Rabat ?? 0m) / 100m))) + " €", request.FilterDiscountedPrice) &&
                        MatchesAllSalesFilter(DecimalPrecision.Format(row.PriceTotal) + " €", request.FilterTotalPrice) &&
                        MatchesAllSalesFilter(row.CustomerFullName, request.FilterCustomerFullName) &&
                        MatchesExactAllSalesFilter(row.ProductNumber, request.ExactProductNumber) &&
                        MatchesExactAllSalesFilter(row.Name, request.ExactName) &&
                        MatchesExactAllSalesFilter(row.Model, request.ExactModel) &&
                        MatchesExactAllSalesFilter(row.Color, request.ExactColor) &&
                        MatchesExactAllSalesFilter(FormatSize(row.Width, row.Length), request.ExactSize) &&
                        MatchesExactAllSalesFilter(row.CustomerFullName, request.ExactCustomerFullName))
                    .ToList();

                var refundsQuery = _context.CustomerProductRefunds
                    .AsNoTracking()
                    .AsQueryable();

                if (!string.IsNullOrWhiteSpace(selectedCustomerFullName))
                {
                    refundsQuery = refundsQuery.Where(refund =>
                        refund.CustomerFullName != null && refund.CustomerFullName.Trim() == selectedCustomerFullName);
                }

                if (request.MinDate.HasValue)
                {
                    refundsQuery = refundsQuery.Where(refund => refund.ReturnedAt >= request.MinDate.Value.Date);
                }

                if (request.MaxDate.HasValue)
                {
                    var nextDay = request.MaxDate.Value.Date.AddDays(1);
                    refundsQuery = refundsQuery.Where(refund => refund.ReturnedAt < nextDay);
                }

                var refundTotal = (await refundsQuery.ToListAsync())
                    .Where(refund => MatchesAllSalesRefund(refund, request))
                    .Sum(refund => refund.RefundAmount);

                var totals = new
                {
                    quantityPerM2 = rows.Where(row => QuantitySplitHelper.IsM2Like(row.PerM2, row.PoMjeri)).Sum(row => row.Quantity),
                    quantityPerUnit = rows.Where(row => !QuantitySplitHelper.IsM2Like(row.PerM2, row.PoMjeri)).Sum(row => row.Quantity),
                    m2 = rows.Sum(row => row.M2Total ?? 0m),
                    price = rows.Sum(row => row.PriceTotal) - refundTotal
                };
                var productNumberColumn = hideIdColumn ? 2 : 3;
                var nameColumn = productNumberColumn + 1;
                var modelColumn = productNumberColumn + 2;
                var colorColumn = productNumberColumn + 3;
                var sizeColumn = productNumberColumn + 4;
                var totalPriceColumn = hideIdColumn
                    ? (showDiscountedPriceColumn ? 13 : 12)
                    : (showDiscountedPriceColumn ? 14 : 13);
                var customerColumn = totalPriceColumn + 1;
                var filterOptions = rows.Select(row => new Dictionary<int, string?>
                {
                    [productNumberColumn] = row.ProductNumber,
                    [nameColumn] = row.Name,
                    [modelColumn] = row.Model,
                    [colorColumn] = row.Color,
                    [sizeColumn] = FormatSize(row.Width, row.Length),
                    [customerColumn] = row.CustomerFullName
                }).ToList();
                var orderedRows = OrderAllSalesRows(rows, request.OrderColumn, request.OrderDirection, hideIdColumn);
                var pageRows = request.ExportAll
                    ? orderedRows.ToList()
                    : orderedRows.Skip(Math.Max(request.Start, 0)).Take(Math.Clamp(request.Length, 10, 100)).ToList();
                var returnUrl = Url.Action(nameof(AllSales), new { customerFullName = selectedCustomerFullName }) ?? Url.Action(nameof(AllSales));
                var rowsHtml = await _razorPartialRenderer.RenderAsync(
                    ControllerContext,
                    "~/Views/Sales/_AllSalesTableRows.cshtml",
                    new AllSalesTableRowsViewModel
                    {
                        Sales = pageRows,
                        HideIdColumn = hideIdColumn,
                        ShowDiscountedPriceColumn = showDiscountedPriceColumn,
                        ReturnUrl = returnUrl
                    });

                return Json(new
                {
                    draw = request.Draw,
                    recordsTotal,
                    recordsFiltered = rows.Count,
                    data = Array.Empty<object>(),
                    rowsHtml,
                    totals,
                    filterOptions
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - unable to load paged all-sales data.");
                return StatusCode(500, new { message = "Unable to load sales data." });
            }
        }

        private static ProdajaViewModel MapAllSalesRow(Prodaja sale)
        {
            var product = sale.Tepih;
            return new ProdajaViewModel
            {
                Id = sale.Id,
                TepihId = sale.TepihId,
                Name = product.Name,
                ProductNumber = product.ProductNumber,
                Model = product.Model,
                Warehouse = product.Warehouse,
                Length = GetSaleLength(product, sale),
                Width = GetSaleWidth(product, sale),
                Color = product.Color,
                Price = sale.Price,
                PerM2 = product.PerM2,
                PoMjeri = product.PoMjeri,
                Quantity = sale.Quantity,
                CustomerFullName = sale.CustomerFullName,
                VrijemeProdaje = sale.VrijemeProdaje,
                M2PerUnit = GetSaleM2PerUnit(product, sale),
                M2Total = GetSaleM2Total(product, sale),
                Rabat = sale.Rabat,
                PriceTotal = GetSaleTotalPrice(product, sale),
                IsDirectSaleProduct = product.CreatedForDirectSale && !product.IsLaterProduct,
                IsProductDisabled = product.Disabled,
                IsDzakSale = sale.DzakAllocations.Count > 0
            };
        }

        private static bool MatchesAllSalesWarehouseFilter(string? warehouse, bool includeKasmir, bool includeNagrada)
        {
            if (includeKasmir && includeNagrada)
            {
                return true;
            }

            if (includeKasmir)
            {
                return string.Equals(warehouse, Tepih.KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase);
            }

            if (includeNagrada)
            {
                return string.Equals(warehouse, Tepih.NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase);
            }

            return string.IsNullOrWhiteSpace(warehouse);
        }

        private static bool MatchesAllSalesTypeFilter(ProdajaViewModel row, bool includeUnit, bool includeM2)
        {
            return QuantitySplitHelper.IsM2Like(row.PerM2, row.PoMjeri) ? includeM2 : includeUnit;
        }

        private static bool MatchesAllSalesRefund(CustomerProductRefund refund, AllSalesTableRequestViewModel request)
        {
            // An independent return has no historical sale row. Do not apply it when a
            // row-only filter is active, because there is no matching row to display.
            if (request.ShowTemporaryOnly ||
                !string.IsNullOrWhiteSpace(request.FilterId) ||
                !string.IsNullOrWhiteSpace(request.FilterM2) ||
                !string.IsNullOrWhiteSpace(request.FilterM2Total) ||
                !string.IsNullOrWhiteSpace(request.FilterQuantity) ||
                !string.IsNullOrWhiteSpace(request.FilterTotalPrice))
            {
                return false;
            }

            if (!MatchesAllSalesWarehouseFilter(refund.Warehouse, request.IncludeKasmir, request.IncludeNagrada) ||
                (QuantitySplitHelper.IsM2Like(refund.PerM2, refund.PoMjeri) ? !request.IncludeM2 : !request.IncludeUnit))
            {
                return false;
            }

            var discountedPrice = DecimalPrecision.Round(refund.Price * (1m - refund.Rabat / 100m));
            return MatchesAllSalesFilter(refund.ProductNumber, request.FilterProductNumber) &&
                   MatchesAllSalesFilter(refund.ProductName, request.FilterName) &&
                   MatchesAllSalesFilter(refund.ProductModel, request.FilterModel) &&
                   MatchesAllSalesFilter(refund.ProductColor, request.FilterColor) &&
                   MatchesAllSalesFilter(FormatSize(refund.Width, refund.Length), request.FilterSize) &&
                   MatchesAllSalesFilter($"{refund.Price:0.00} €", request.FilterPrice) &&
                   MatchesAllSalesFilter(DecimalPrecision.Format(refund.Rabat), request.FilterRabat) &&
                   MatchesAllSalesFilter(DecimalPrecision.Format(discountedPrice) + " €", request.FilterDiscountedPrice) &&
                   MatchesAllSalesFilter(refund.CustomerFullName, request.FilterCustomerFullName) &&
                   MatchesExactAllSalesFilter(refund.ProductNumber, request.ExactProductNumber) &&
                   MatchesExactAllSalesFilter(refund.ProductName, request.ExactName) &&
                   MatchesExactAllSalesFilter(refund.ProductModel, request.ExactModel) &&
                   MatchesExactAllSalesFilter(refund.ProductColor, request.ExactColor) &&
                   MatchesExactAllSalesFilter(FormatSize(refund.Width, refund.Length), request.ExactSize) &&
                   MatchesExactAllSalesFilter(refund.CustomerFullName, request.ExactCustomerFullName);
        }

        private static bool MatchesAllSalesFilter(string? value, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(value) && filter
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .All(term => value.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        }

        private static bool MatchesExactAllSalesFilter(string? value, string? exactFilter)
        {
            return string.IsNullOrWhiteSpace(exactFilter) ||
                   string.Equals(value?.Trim(), exactFilter.Trim(), StringComparison.CurrentCultureIgnoreCase);
        }

        private static string NormalizeCustomerName(string? customerName)
        {
            return customerName?.Trim().ToUpperInvariant() ?? string.Empty;
        }

        private static IOrderedEnumerable<ProdajaViewModel> OrderAllSalesRows(
            IEnumerable<ProdajaViewModel> rows,
            int column,
            string? direction,
            bool hideIdColumn)
        {
            var descending = !string.Equals(direction, "asc", StringComparison.OrdinalIgnoreCase);
            var productNumberColumn = hideIdColumn ? 2 : 3;
            var nameColumn = productNumberColumn + 1;
            var modelColumn = productNumberColumn + 2;
            var colorColumn = productNumberColumn + 3;
            var sizeColumn = productNumberColumn + 4;
            var m2Column = productNumberColumn + 5;
            var m2TotalColumn = productNumberColumn + 6;
            var quantityColumn = productNumberColumn + 7;
            var priceColumn = productNumberColumn + 8;
            var rabatColumn = productNumberColumn + 9;
            var discountedPriceColumn = productNumberColumn + 10;
            var totalPriceColumn = hideIdColumn ? (discountedPriceColumn + 1) : discountedPriceColumn;
            var customerColumn = totalPriceColumn + 1;

            if (column == 0 || column == 1)
                return descending ? rows.OrderByDescending(row => row.VrijemeProdaje) : rows.OrderBy(row => row.VrijemeProdaje);
            if (!hideIdColumn && column == 2)
                return descending ? rows.OrderByDescending(row => row.Id) : rows.OrderBy(row => row.Id);
            if (column == productNumberColumn)
                return descending ? rows.OrderByDescending(row => row.ProductNumber, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.ProductNumber, StringComparer.CurrentCultureIgnoreCase);
            if (column == nameColumn)
                return descending ? rows.OrderByDescending(row => row.Name, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase);
            if (column == modelColumn)
                return descending ? rows.OrderByDescending(row => row.Model, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Model, StringComparer.CurrentCultureIgnoreCase);
            if (column == colorColumn)
                return descending ? rows.OrderByDescending(row => row.Color, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.Color, StringComparer.CurrentCultureIgnoreCase);
            if (column == sizeColumn)
                return descending ? rows.OrderByDescending(row => FormatSize(row.Width, row.Length), StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => FormatSize(row.Width, row.Length), StringComparer.CurrentCultureIgnoreCase);
            if (column == m2Column)
                return descending ? rows.OrderByDescending(row => row.M2PerUnit) : rows.OrderBy(row => row.M2PerUnit);
            if (column == m2TotalColumn)
                return descending ? rows.OrderByDescending(row => row.M2Total) : rows.OrderBy(row => row.M2Total);
            if (column == quantityColumn)
                return descending ? rows.OrderByDescending(row => row.Quantity) : rows.OrderBy(row => row.Quantity);
            if (column == priceColumn)
                return descending ? rows.OrderByDescending(row => row.Price) : rows.OrderBy(row => row.Price);
            if (column == rabatColumn)
                return descending ? rows.OrderByDescending(row => row.Rabat) : rows.OrderBy(row => row.Rabat);
            if (hideIdColumn && column == discountedPriceColumn)
                return descending ? rows.OrderByDescending(row => DecimalPrecision.Round(row.Price * (1m - (row.Rabat ?? 0m) / 100m))) : rows.OrderBy(row => DecimalPrecision.Round(row.Price * (1m - (row.Rabat ?? 0m) / 100m)));
            if (column == totalPriceColumn)
                return descending ? rows.OrderByDescending(row => row.PriceTotal) : rows.OrderBy(row => row.PriceTotal);
            if (column == customerColumn)
                return descending ? rows.OrderByDescending(row => row.CustomerFullName, StringComparer.CurrentCultureIgnoreCase) : rows.OrderBy(row => row.CustomerFullName, StringComparer.CurrentCultureIgnoreCase);

            return rows.OrderByDescending(row => row.VrijemeProdaje);
        }

        public async Task<IActionResult> Details(
            string customer,
            DateTime? saleTime,
            DateTime? saleDate,
            bool groupByDay = false,
            string? returnFromDetails = null,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null,
            int? highlightProductId = null,
            int? highlightSaleId = null,
            bool highlightGroupedTotal = false,
            bool isReservation = false,
            int? dailySalesCompletionId = null,
            bool splitDailyCompletionGroup = false)
        {
            if (!await CanCurrentEmployeeViewSalesAsync())
            {
                return Forbid();
            }

            try
            {
                var isEmployeeOnly = IsEmployeeOnly();
                var canViewTotalPrice = true;

                if (isEmployeeOnly)
                {
                    var requestedSaleDate = groupByDay ? saleDate?.Date : saleTime?.Date;
                    if (!requestedSaleDate.HasValue || requestedSaleDate.Value != DateTime.Today)
                    {
                        return Forbid();
                    }

                    var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                    canViewTotalPrice = !string.IsNullOrWhiteSpace(userId) &&
                        await _context.Users
                            .AsNoTracking()
                            .Where(user => user.Id == userId)
                            .Select(user => user.CanViewGeneralPrices)
                            .FirstOrDefaultAsync();
                }

                var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
                var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
                var salesQuery = (isReservation
                        ? _context.Prodaje.IgnoreQueryFilters()
                        : _context.Prodaje)
                    .Include(sale => sale.DzakAllocations)
                    .Include(sale => sale.Tepih)
                    .Where(sale => !sale.Disabled && sale.IsReservation == isReservation)
                    .AsNoTracking();

                // A completed block must remain addressable even if a line was later edited.
                if (!groupByDay || !splitDailyCompletionGroup || !dailySalesCompletionId.HasValue)
                {
                    salesQuery = salesQuery.Where(sale => sale.CustomerFullName == customer);
                }

                if (groupByDay)
                {
                    if (!saleDate.HasValue)
                    {
                        return BadRequest("Sale date is required for grouped by day details.");
                    }

                    var dayStart = saleDate.Value.Date;
                    var nextDay = dayStart.AddDays(1);
                    salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje >= dayStart && sale.VrijemeProdaje < nextDay);

                    if (splitDailyCompletionGroup)
                    {
                        salesQuery = dailySalesCompletionId.HasValue
                            ? salesQuery.Where(sale => sale.DailySalesCompletionId == dailySalesCompletionId)
                            : salesQuery.Where(sale => sale.DailySalesCompletionId == null);
                    }
                }
                else
                {
                    if (!saleTime.HasValue)
                    {
                        return BadRequest("Sale time is required for separated details.");
                    }

                    salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje == saleTime.Value);
                }

                var sales = await salesQuery.ToListAsync();

                var query = sales.Select(prodaja => new SaleDetailsViewModel
                {
                    Id = prodaja.Id,
                    TepihId = prodaja.TepihId,
                    Name = prodaja.Tepih.Name,
                    ProductNumber = prodaja.Tepih.ProductNumber,
                    Model = prodaja.Tepih.Model,
                    Warehouse = prodaja.Tepih.Warehouse,
                    Length = GetSaleLength(prodaja.Tepih, prodaja),
                    Width = GetSaleWidth(prodaja.Tepih, prodaja),
                    Color = prodaja.Tepih.Color,
                    Price = prodaja.Price,
                    PerM2 = prodaja.Tepih.PerM2,
                    PoMjeri = prodaja.Tepih.PoMjeri,
                    Quantity = prodaja.Quantity,
                    M2PerUnit = GetSaleM2PerUnit(prodaja.Tepih, prodaja),
                    M2Total = GetSaleM2Total(prodaja.Tepih, prodaja),
                    Disabled = prodaja.Tepih.Disabled,
                    Seller = prodaja.Prodavac,
                    Rabat = prodaja.Rabat,
                    PriceTotal = GetSaleTotalPrice(prodaja.Tepih, prodaja),
                    IsDirectSaleProduct = prodaja.Tepih.CreatedForDirectSale && !prodaja.Tepih.IsLaterProduct,
                    IsDzakSale = prodaja.DzakAllocations.Count > 0
                })
                .OrderBy(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri) ? 0 : 1)
                .ThenBy(item => item.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Model ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Color ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Width ?? int.MaxValue)
                .ThenBy(item => item.Length ?? int.MaxValue)
                .ThenBy(item => item.ProductNumber ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

                var displayMoment = groupByDay
                    ? saleDate!.Value.Date
                    : saleTime!.Value;
                var completionIds = sales
                    .Select(sale => sale.DailySalesCompletionId)
                    .Distinct()
                    .ToList();
                var detailsCompletionId = completionIds.Count == 1
                    ? completionIds[0]
                    : null;
                // Completion markers are retained as history, but their lock and color are
                // meaningful only while the represented sale date is still today.
                var isDetailsCompleted = detailsCompletionId.HasValue &&
                    displayMoment.Date == DateTime.Today;
                var canToggleDetailsCompletion =
                    IsAdminSalesUser() &&
                    !isReservation &&
                    sales.Count > 0 &&
                    completionIds.Count == 1 &&
                    displayMoment.Date == DateTime.Today;
                string? detailsCompletionColor = null;

                if (isDetailsCompleted)
                {
                    var completedGroups = await _context.DailySalesCompletions
                        .AsNoTracking()
                        .Where(completion =>
                            completion.SaleDate == DateTime.Today &&
                            _context.Prodaje.Any(sale =>
                                !sale.Disabled &&
                                sale.DailySalesCompletionId == completion.Id))
                        .OrderBy(completion => completion.CompletedUtc)
                        .ThenBy(completion => completion.Id)
                        .Select(completion => completion.Id)
                        .ToListAsync();
                    var completionColorIndex = completedGroups.IndexOf(detailsCompletionId.Value);
                    if (completionColorIndex >= 0)
                    {
                        detailsCompletionColor =
                            DailySalesCompletionColors[completionColorIndex % DailySalesCompletionColors.Length];
                    }
                }

                ViewBag.CustomerFullName = customer;
                ViewBag.SaleTime = isEmployeeOnly
                    ? displayMoment.ToString("HH:mm:ss")
                    : groupByDay
                        ? displayMoment.ToString("dd-MM-yyyy")
                        : displayMoment.ToString("dd-MM-yyyy HH:mm:ss");
                ViewBag.SaleTimeIso = displayMoment.ToString("o");
                ViewBag.SaleTimeLabel = isReservation
                    ? GetLocalizedText("ReservationTime", "Reservation Time")
                    : groupByDay
                        ? Inventar.Resources.Resource.Day
                        : Inventar.Resources.Resource.SaleTime;
                ViewBag.IsGroupedByDay = groupByDay;
                ViewBag.SaleDateIso = saleDate?.ToString("o");
                ViewBag.HighlightProductId = highlightProductId;
                ViewBag.HighlightSaleId = highlightSaleId;
                ViewBag.HighlightGroupedTotal = highlightGroupedTotal;
                ViewBag.IsReservation = isReservation;
                ViewBag.DailySalesCompletionId = detailsCompletionId;
                ViewBag.SplitDailyCompletionGroup = splitDailyCompletionGroup;
                ViewData["DetailsIncludeKasmir"] = warehouseFilter.IncludeKasmir;
                ViewData["DetailsIncludeNagrada"] = warehouseFilter.IncludeNagrada;
                ViewData["DetailsIncludeUnit"] = typeFilter.IncludeUnit;
                ViewData["DetailsIncludeM2"] = typeFilter.IncludeM2;
                ViewData["DetailsIsEmployee"] = isEmployeeOnly;
                ViewData["DetailsCanViewTotalPrice"] = canViewTotalPrice;
                ViewData["DetailsCanToggleDailySalesCompletion"] = canToggleDetailsCompletion;
                ViewData["DetailsIsCompleted"] = isDetailsCompleted;
                ViewData["DetailsCompletionColor"] = detailsCompletionColor;
                ViewBag.ReturnFromDetails = returnFromDetails;
                ViewBag.ReturnUrl = BuildCurrentSalesLocalUrl();

                return View(query);
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Details: Error loading details sales");
                ModelState.AddModelError("", "Došlo je do greške prilikom učitavanja podataka.");
                return StatusCode(500, "An error occurred while loading data! Please try again.");
            }

        }

        [HttpPost]
        public async Task<IActionResult> SaveDetailsChanges([FromBody] SaleDetailsChangesRequestViewModel model)
        {
            if (!await CanCurrentEmployeeViewSalesAsync())
            {
                return Forbid();
            }

            var isEmployeeOnly = IsEmployeeOnly();
            var employeeQuantityChanges = new List<(Prodaja Sale, int PreviousQuantity, int NewQuantity)>();

            if (string.IsNullOrWhiteSpace(model.Customer) || model.Lines.Count == 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.")
                });
            }

            if ((model.GroupByDay && !model.SaleDate.HasValue) ||
                (!model.GroupByDay && !model.SaleTime.HasValue))
            {
                return BadRequest(new
                {
                    success = false,
                    message = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.")
                });
            }

            var requestedLines = model.Lines
                .GroupBy(line => line.Id)
                .ToDictionary(group => group.Key, group => group.Last());

            if (requestedLines.Count != model.Lines.Count || requestedLines.Keys.Any(id => id <= 0))
            {
                return BadRequest(new
                {
                    success = false,
                    message = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.")
                });
            }

            foreach (var line in requestedLines.Values)
            {
                if (line.Quantity < 0)
                {
                    return BadRequest(new { success = false, message = Inventar.Resources.Resource.InvalidQuantity });
                }

                if (!isEmployeeOnly &&
                    (line.Rabat is < 0m or > 100m ||
                     DecimalPrecision.Round(line.Rabat) != line.Rabat))
                {
                    return BadRequest(new { success = false, message = GetLocalizedText("InvalidRabat", "Enter a rabat between 0 and 100.") });
                }

                if (!isEmployeeOnly &&
                    (line.DiscountedPrice < 0m || DecimalPrecision.Round(line.DiscountedPrice) != line.DiscountedPrice))
                {
                    return BadRequest(new { success = false, message = GetLocalizedText("InvalidDiscountedPrice", "Discounted price cannot be greater than the original price.") });
                }
            }

            try
            {
                var salesQuery = (model.IsReservation
                        ? _context.Prodaje.IgnoreQueryFilters()
                        : _context.Prodaje)
                    .Include(sale => sale.DzakAllocations)
                    .Include(sale => sale.Tepih)
                        .ThenInclude(product => product.Dzaks)
                    .AsSplitQuery()
                    .Where(sale =>
                        !sale.Disabled &&
                        sale.IsReservation == model.IsReservation &&
                        sale.CustomerFullName == model.Customer &&
                        requestedLines.Keys.Contains(sale.Id));

                if (model.GroupByDay)
                {
                    var dayStart = model.SaleDate!.Value.Date;
                    var nextDay = dayStart.AddDays(1);
                    salesQuery = salesQuery.Where(sale =>
                        sale.VrijemeProdaje >= dayStart &&
                        sale.VrijemeProdaje < nextDay);
                }
                else
                {
                    salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje == model.SaleTime!.Value);
                }

                var sales = await salesQuery.ToListAsync();
                if (sales.Count != requestedLines.Count)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.")
                    });
                }

                // Employees can amend quantities only for today's sales or reservations. Prices and rabats
                // are deliberately read from the database below, never from the submitted payload.
                if (isEmployeeOnly &&
                    sales.Any(sale => sale.VrijemeProdaje.Date != DateTime.Today))
                {
                    return Forbid();
                }

                // Validate every row before altering stock or prices so this remains an all-or-nothing save.
                foreach (var sale in sales)
                {
                    var change = requestedLines[sale.Id];
                    if (!isEmployeeOnly && change.DiscountedPrice > sale.Price)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = GetLocalizedText("InvalidDiscountedPrice", "Discounted price cannot be greater than the original price.")
                        });
                    }

                    var quantityIsFixed = (sale.Tepih.CreatedForDirectSale && !sale.Tepih.IsLaterProduct) || sale.DzakAllocations.Count > 0;
                    if (quantityIsFixed && change.Quantity != sale.Quantity)
                    {
                        return BadRequest(new
                        {
                            success = false,
                            message = sale.DzakAllocations.Count > 0
                                ? Inventar.Resources.Resource.ResourceManager.GetString("FixedQuantityForSackSale") ??
                                    "Quantity for the sack sale is fixed."
                                : Inventar.Resources.Resource.ResourceManager.GetString("FixedQuantityForDirectSaleProduct") ??
                                    "Quantity for the direct-sale product is fixed."
                        });
                    }

                    if (!model.IsReservation || change.Quantity == sale.Quantity || quantityIsFixed)
                    {
                        continue;
                    }

                    if (sale.Tepih.PoMjeri)
                    {
                        var consumedLength = sale.ConsumedLength ?? sale.CustomLength ?? 0;
                        var remainingLength = await GetRemainingPoMjeriLengthAsync(sale.Tepih);
                        var maximumQuantity = consumedLength > 0
                            ? sale.Quantity + remainingLength / consumedLength
                            : sale.Quantity;
                        if (change.Quantity > maximumQuantity)
                        {
                            return BadRequest(new
                            {
                                success = false,
                                message = Inventar.Resources.Resource.InvalidQuantity
                            });
                        }
                    }
                    else
                    {
                        var reservedByOtherReservations = Math.Max(
                            sale.Tepih.ReservedQuantity - sale.Quantity,
                            0);
                        var maximumQuantity = Math.Max(
                            DzakHelper.CalculateEffectiveQuantity(sale.Tepih.Quantity, sale.Tepih.Dzaks) -
                            reservedByOtherReservations,
                            0);
                        if (change.Quantity > maximumQuantity)
                        {
                            return BadRequest(new
                            {
                                success = false,
                                message = Inventar.Resources.Resource.InvalidQuantity
                            });
                        }
                    }
                }

                foreach (var sale in sales)
                {
                    var change = requestedLines[sale.Id];
                    var originalQuantity = sale.Quantity;
                    var product = sale.Tepih;

                    if (isEmployeeOnly && originalQuantity != change.Quantity)
                    {
                        employeeQuantityChanges.Add((sale, originalQuantity, change.Quantity));
                    }

                    sale.Quantity = change.Quantity;
                    if (!isEmployeeOnly)
                    {
                        sale.Rabat = sale.Price == 0m
                            ? 0m
                            : DecimalPrecision.Round((sale.Price - change.DiscountedPrice) / sale.Price * 100m);
                    }

                    if (model.IsReservation && sale.Quantity != originalQuantity)
                    {
                        product.ReservedQuantity = Math.Max(
                            product.ReservedQuantity + sale.Quantity - originalQuantity,
                            0);
                    }
                    else if (!product.PoMjeri && !product.CreatedForDirectSale && sale.Quantity != originalQuantity)
                    {
                        product.Quantity -= sale.Quantity - originalQuantity;
                    }
                }

                if (isEmployeeOnly && !model.IsReservation && employeeQuantityChanges.Count > 0)
                {
                    var actorName = BuildCurrentActorName();
                    foreach (var quantityChange in employeeQuantityChanges)
                    {
                        _context.AdminNotifications.Add(new AdminNotification
                        {
                            NotificationKey = $"employee-sale-quantity:{Guid.NewGuid():N}",
                            Type = AdminNotificationTypes.EmployeeSaleQuantityChanged,
                            TepihId = quantityChange.Sale.TepihId,
                            ProdajaId = quantityChange.Sale.Id,
                            CustomerFullName = quantityChange.Sale.CustomerFullName,
                            SaleTime = quantityChange.Sale.VrijemeProdaje,
                            ProductName = quantityChange.Sale.Tepih.Name,
                            ProductNumber = quantityChange.Sale.Tepih.ProductNumber,
                            ActorFullName = actorName,
                            Details = $"{quantityChange.PreviousQuantity} -> {quantityChange.NewQuantity}",
                            CreatedUtc = DateTime.UtcNow
                        });
                    }
                }

                if (isEmployeeOnly && model.IsReservation && employeeQuantityChanges.Count > 0)
                {
                    var actorName = BuildCurrentActorName();
                    foreach (var quantityChange in employeeQuantityChanges)
                    {
                        _context.AdminNotifications.Add(new AdminNotification
                        {
                            NotificationKey = $"employee-reservation-change:{Guid.NewGuid():N}",
                            Type = AdminNotificationTypes.EmployeeReservationChanged,
                            TepihId = quantityChange.Sale.TepihId,
                            ProdajaId = quantityChange.Sale.Id,
                            CustomerFullName = quantityChange.Sale.CustomerFullName,
                            SaleTime = quantityChange.Sale.VrijemeProdaje,
                            ProductName = quantityChange.Sale.Tepih.Name,
                            ProductNumber = quantityChange.Sale.Tepih.ProductNumber,
                            ActorFullName = actorName,
                            Details = $"{quantityChange.PreviousQuantity} -> {quantityChange.NewQuantity}",
                            CreatedUtc = DateTime.UtcNow
                        });
                    }
                }

                await _context.SaveChangesAsync();
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - SaveDetailsChanges: Error saving sale details for {Customer}.", model.Customer);
                return StatusCode(500, new
                {
                    success = false,
                    message = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.")
                });
            }
        }

        [HttpGet]
        public async Task<IActionResult> AddSale(
            string customer,
            DateTime? saleTime,
            DateTime? saleDate = null,
            bool groupByDay = false,
            string? returnFromDetails = null,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null,
            bool isReservation = false,
            int? dailySalesCompletionId = null,
            bool splitDailyCompletionGroup = false)
        {
            if (!await CanCurrentEmployeeViewSalesAsync())
            {
                return Forbid();
            }

            if (IsEmployeeOnly())
            {
                var requestedSaleDate = groupByDay ? saleDate?.Date : saleTime?.Date;
                if (!requestedSaleDate.HasValue || requestedSaleDate.Value != DateTime.Today)
                {
                    return Forbid();
                }
            }

            if (string.IsNullOrWhiteSpace(customer))
            {
                return BadRequest("Customer is required when adding to a sale.");
            }

            var salesForTargetQuery = (isReservation
                    ? _context.Prodaje.IgnoreQueryFilters()
                    : _context.Prodaje)
                .Where(sale =>
                    !sale.Disabled &&
                    sale.IsReservation == isReservation &&
                    !sale.Tepih.Disabled);

            if (!groupByDay || !splitDailyCompletionGroup || !dailySalesCompletionId.HasValue)
            {
                salesForTargetQuery = salesForTargetQuery.Where(sale => sale.CustomerFullName == customer);
            }

            if (groupByDay)
            {
                if (!saleDate.HasValue)
                {
                    return BadRequest("Sale date is required when adding to a grouped-by-day sale.");
                }

                var dayStart = saleDate.Value.Date;
                var nextDay = dayStart.AddDays(1);
                if (splitDailyCompletionGroup)
                {
                    salesForTargetQuery = dailySalesCompletionId.HasValue
                        ? salesForTargetQuery.Where(sale => sale.DailySalesCompletionId == dailySalesCompletionId)
                        : salesForTargetQuery.Where(sale => sale.DailySalesCompletionId == null);
                }
                saleTime = await salesForTargetQuery
                    .Where(sale => sale.VrijemeProdaje >= dayStart && sale.VrijemeProdaje < nextDay)
                    .OrderByDescending(sale => sale.VrijemeProdaje)
                    .ThenByDescending(sale => sale.Id)
                    .Select(sale => (DateTime?)sale.VrijemeProdaje)
                    .FirstOrDefaultAsync();
            }

            if (!saleTime.HasValue)
            {
                return groupByDay
                    ? NotFound("No separated sale was found for this customer on the selected day.")
                    : BadRequest("Customer and sale time are required when adding to a separated sale.");
            }

            IQueryable<Prodaja> existingSalesQuery = salesForTargetQuery
                .Include(sale => sale.Tepih)
                .Include(sale => sale.DzakAllocations);

            if (groupByDay)
            {
                var dayStart = saleTime.Value.Date;
                var nextDay = dayStart.AddDays(1);
                existingSalesQuery = existingSalesQuery.Where(sale =>
                    sale.VrijemeProdaje >= dayStart &&
                    sale.VrijemeProdaje < nextDay);

                if (splitDailyCompletionGroup)
                {
                    existingSalesQuery = dailySalesCompletionId.HasValue
                        ? existingSalesQuery.Where(sale => sale.DailySalesCompletionId == dailySalesCompletionId)
                        : existingSalesQuery.Where(sale => sale.DailySalesCompletionId == null);
                }
            }
            else
            {
                existingSalesQuery = existingSalesQuery.Where(sale => sale.VrijemeProdaje == saleTime.Value);
            }

            var existingSales = await existingSalesQuery
                .OrderBy(sale => sale.VrijemeProdaje)
                .ThenBy(sale => sale.Id)
                .ToListAsync();

            if (existingSales.Count == 0)
            {
                return NotFound(groupByDay
                    ? "No sales could be found for this customer on the selected day."
                    : "The separated sale could not be found.");
            }

            var targetSale = existingSales.First(sale => sale.VrijemeProdaje == saleTime.Value);

            var scannedProducts = existingSales
                .Select(sale =>
                {
                    var scannedProduct = new ScannedProductViewModel
                    {
                        ExistingSaleId = sale.Id,
                        Id = sale.TepihId,
                        ProductNumber = sale.Tepih.ProductNumber,
                        Name = sale.Tepih.Name,
                        Model = sale.Tepih.Model,
                        Warehouse = sale.Tepih.Warehouse,
                        Color = sale.Tepih.Color,
                        Quantity = sale.Quantity,
                        Length = GetSaleLength(sale.Tepih, sale),
                        Width = GetSaleWidth(sale.Tepih, sale),
                        OriginalLength = GetSaleLength(sale.Tepih, sale),
                        OriginalWidth = GetSaleWidth(sale.Tepih, sale),
                        ConsumedLengthPerUnit = sale.ConsumedLength,
                        M2PerUnit = GetSaleM2PerUnit(sale.Tepih, sale),
                        Price = sale.Price,
                        Rabat = sale.Rabat,
                        PerM2 = sale.Tepih.PerM2,
                        PoMjeri = sale.Tepih.PoMjeri,
                        IsDzakSale = sale.DzakAllocations.Count > 0,
                        DzakAllocations = sale.DzakAllocations
                            .Select(allocation => new DzakAllocationItemViewModel
                            {
                                DzakId = allocation.SourceDzakId,
                                SackCapacity = allocation.SackCapacity,
                                Warehouse = allocation.Warehouse,
                                SelectedAmount = allocation.Amount
                            })
                            .ToList(),
                        IsDirectSaleProduct = sale.Tepih.CreatedForDirectSale && !sale.Tepih.IsLaterProduct,
                        IsLaterProduct = sale.Tepih.IsLaterProduct,
                        DirectSaleOriginalTotal = sale.DirectSaleOriginalTotal,
                        UnID = sale.Tepih.UnID
                    };

                    scannedProduct.M2Total = GetSaleM2Total(sale.Tepih, sale);
                    scannedProduct.PriceTotal = sale.DirectSaleOriginalTotal ?? GetSaleTotalPrice(sale.Tepih, sale);
                    return scannedProduct;
                })
                .ToList();

            foreach (var productGroup in scannedProducts.GroupBy(product => new
            {
                Name = (product.Name ?? string.Empty).Trim().ToUpperInvariant(),
                ProductNumber = (product.ProductNumber ?? string.Empty).Trim().ToUpperInvariant(),
                product.Width,
                product.Length,
                product.PerM2,
                product.PoMjeri,
                product.Price,
                product.IsDzakSale,
                product.IsDirectSaleProduct,
                product.IsLaterProduct
            }))
            {
                if (productGroup.Key.IsLaterProduct)
                {
                    continue;
                }

                var groupRabat = productGroup.Select(product => product.Rabat ?? 0).DefaultIfEmpty().Max();
                foreach (var product in productGroup)
                {
                    product.Rabat = groupRabat;
                    product.PriceTotal = InventoryPricingHelper.CalculateDiscountedLineTotal(
                        product.PerM2,
                        product.PoMjeri,
                        product.Price,
                        product.Width,
                        product.Length,
                        product.Quantity,
                        product.Rabat);

                    if (product.IsDirectSaleProduct)
                    {
                        product.DirectSaleOriginalTotal = product.PriceTotal;
                    }
                }
            }

            var detailsUrl = Url.Action(nameof(Details), new
            {
                customer,
                saleTime = groupByDay ? null : (DateTime?)saleTime.Value,
                saleDate = groupByDay ? (DateTime?)saleTime.Value.Date : null,
                groupByDay,
                returnFromDetails,
                includeKasmir,
                includeNagrada,
                includeUnit,
                includeM2,
                isReservation,
                dailySalesCompletionId,
                splitDailyCompletionGroup
            });

            SaleEditSession.Set(HttpContext.Session, new SaleEditSessionContext
            {
                ExistingSaleIds = existingSales.Select(sale => sale.Id).ToList(),
                CustomerFullName = targetSale.CustomerFullName,
                SaleTime = saleTime.Value,
                SaleDate = groupByDay ? saleTime.Value.Date : null,
                IsGroupedByDay = groupByDay,
                PlannedPaymentType = targetSale.PlannedPaymentType,
                ReturnToDetailsUrl = detailsUrl,
                IsReservation = isReservation,
                DailySalesCompletionId = dailySalesCompletionId
            });
            HttpContext.Session.SetString("scannedProducts", JsonConvert.SerializeObject(scannedProducts));

            return RedirectToAction("QRCodeScanning", "InventoryItem");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteGroupedSale(
            string customer,
            DateTime? saleTime,
            DateTime? saleDate,
            bool groupByDay = false,
            string? returnFromDetails = null,
            bool isReservation = false,
            int? dailySalesCompletionId = null,
            bool splitDailyCompletionGroup = false)
        {
            // A grouped-by-day request is identifiable by its day even if a browser omits the boolean form value.
            var deleteByDay = groupByDay || (saleDate.HasValue && !saleTime.HasValue);

            try
            {
                var salesQuery = (isReservation
                        ? _context.Prodaje.IgnoreQueryFilters()
                        : _context.Prodaje)
                    .Include(sale => sale.DzakAllocations)
                    .Include(sale => sale.Tepih)
                        .ThenInclude(product => product.Dzaks)
                    .AsSplitQuery()
                    .Where(sale => sale.IsReservation == isReservation);

                if (!deleteByDay || !splitDailyCompletionGroup || !dailySalesCompletionId.HasValue)
                {
                    salesQuery = salesQuery.Where(sale => sale.CustomerFullName == customer);
                }

                if (deleteByDay)
                {
                    if (!saleDate.HasValue)
                    {
                        return BadRequest("Sale date is required for grouped by day deletion.");
                    }

                    var dayStart = saleDate.Value.Date;
                    var nextDay = dayStart.AddDays(1);
                    salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje >= dayStart && sale.VrijemeProdaje < nextDay);

                    if (splitDailyCompletionGroup)
                    {
                        salesQuery = dailySalesCompletionId.HasValue
                            ? salesQuery.Where(sale => sale.DailySalesCompletionId == dailySalesCompletionId)
                            : salesQuery.Where(sale => sale.DailySalesCompletionId == null);
                    }
                }
                else
                {
                    if (!saleTime.HasValue)
                    {
                        return BadRequest("Sale time is required for separated deletion.");
                    }

                    salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje == saleTime.Value);
                }

                var sales = await salesQuery.ToListAsync();

                if (sales.Count == 0)
                {
                    _logger.LogError(
                        "Sales Controller - DeleteGroupedSale: Couldn't find grouped sale for customer {customer} at {saleMarker} (groupByDay: {groupByDay})",
                        customer,
                        deleteByDay ? saleDate : saleTime,
                        deleteByDay);
                    return NotFound("Grouped sale not found.");
                }

                var directSaleProductIds = new HashSet<int>();

                foreach (var sale in sales)
                {
                    var product = sale.Tepih;
                    if (product == null)
                    {
                        _logger.LogError("Sales Controller - DeleteGroupedSale: Couldn't find a product with an ID: {id}", sale.TepihId);
                        return NotFound("Product not found for this grouped sale.");
                    }

                    if (isReservation)
                    {
                        product.ReservedQuantity = Math.Max(product.ReservedQuantity - sale.Quantity, 0);
                        if (product.CreatedForDirectSale)
                        {
                            directSaleProductIds.Add(product.Id);
                        }
                        _context.Prodaje.Remove(sale);
                        continue;
                    }

                    if (!product.PoMjeri && !product.CreatedForDirectSale)
                    {
                        if (sale.DzakAllocations.Count > 0)
                        {
                            RestoreDzakSaleAllocations(product, sale.DzakAllocations);
                        }
                        else
                        {
                            product.Quantity += sale.Quantity;
                        }
                    }

                    if (product.CreatedForDirectSale)
                    {
                        directSaleProductIds.Add(product.Id);
                    }

                    _context.Prodaje.Remove(sale);
                }

                await _context.SaveChangesAsync();

                foreach (var productId in directSaleProductIds)
                {
                    await RemoveDirectSaleProductIfUnusedAsync(productId);
                }

                var splited = returnFromDetails?.Split("/") ?? Array.Empty<string>();

                if (splited.LastOrDefault() == "AllSales")
                {
                    return RedirectToAction("AllSales", "Sales");
                }

                if (splited.Length >= 2 && splited[splited.Length - 2] == "ShowBuys")
                {
                    var buyerId = splited.LastOrDefault();
                    return RedirectToAction("Index", "Buyer", new { id = buyerId });
                }

                return isReservation
                    ? RedirectToAction(nameof(Reservations))
                    : RedirectToAction("Index", "Sales");
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Sales Controller - DeleteGroupedSale: Error deleting grouped sale for customer {customer} at {saleMarker} (groupByDay: {groupByDay})",
                    customer,
                    deleteByDay ? saleDate : saleTime,
                    deleteByDay);
                ModelState.AddModelError("", "Došlo je do greške prilikom brisanja prodaje.");
                return StatusCode(500, "An error occurred while deleting grouped sale! Please try again.");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MoveReservationToSales(
            string customer,
            DateTime? saleTime,
            string? returnFromDetails = null)
        {
            if (!await CanCurrentEmployeeViewSalesAsync())
            {
                return Forbid();
            }

            if (string.IsNullOrWhiteSpace(customer) || !saleTime.HasValue)
            {
                return BadRequest("Customer and reservation time are required.");
            }

            if (IsEmployeeOnly() && saleTime.Value.Date != DateTime.Today)
            {
                return Forbid();
            }

            try
            {
                var reservations = await _context.Prodaje
                    .IgnoreQueryFilters()
                    .Include(reservation => reservation.DzakAllocations)
                    .Include(reservation => reservation.Tepih)
                        .ThenInclude(product => product.Dzaks)
                    .Where(reservation =>
                        !reservation.Disabled &&
                        reservation.IsReservation &&
                        reservation.CustomerFullName == customer &&
                        reservation.VrijemeProdaje == saleTime.Value)
                    .ToListAsync();

                if (reservations.Count == 0)
                {
                    return NotFound("Reservation not found.");
                }

                var customerExists = await _context.Kupci
                    .AnyAsync(buyer => buyer.CustomerFullName == customer);
                if (!customerExists)
                {
                    _context.Kupci.Add(new Kupac
                    {
                        CustomerFullName = customer
                    });
                }

                // Reservation groups are identified by their shared timestamp. Keep the
                // confirmation time at second precision, matching the scanner-created sales.
                var confirmationTime = DateTime.Now;
                confirmationTime = confirmationTime.AddTicks(
                    -(confirmationTime.Ticks % TimeSpan.TicksPerSecond));
                foreach (var reservation in reservations)
                {
                    var product = reservation.Tepih;
                    if (product.Disabled)
                    {
                        TempData["ErrorMessage"] = GetLocalizedText(
                            "ReservedProductUnavailable",
                            "A reserved product is no longer available.");
                        return RedirectToAction(nameof(Details), new
                        {
                            customer,
                            saleTime,
                            groupByDay = false,
                            isReservation = true,
                            returnFromDetails
                        });
                    }

                    if (!product.PoMjeri && !product.CreatedForDirectSale)
                    {
                        if (reservation.DzakAllocations.Count > 0)
                        {
                            DepleteReservedDzakAllocations(product, reservation.DzakAllocations);
                        }
                        else
                        {
                            product.Quantity -= reservation.Quantity;
                        }
                    }

                    product.ReservedQuantity = Math.Max(product.ReservedQuantity - reservation.Quantity, 0);
                    reservation.VrijemeProdaje = confirmationTime;
                    reservation.IsReservation = false;
                }

                if (IsEmployeeOnly())
                {
                    _context.AdminNotifications.Add(new AdminNotification
                    {
                        NotificationKey = $"employee-reservation-moved:{Guid.NewGuid():N}",
                        Type = AdminNotificationTypes.EmployeeReservationMovedToSales,
                        ProdajaId = reservations[0].Id,
                        CustomerFullName = customer,
                        SaleTime = confirmationTime,
                        ActorFullName = BuildCurrentActorName(),
                        CreatedUtc = DateTime.UtcNow
                    });
                }

                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = GetLocalizedText(
                    "ReservationMovedToSales",
                    "Reservation was moved to sales successfully.");

                return RedirectToAction(nameof(Details), new
                {
                    customer,
                    saleTime = confirmationTime,
                    groupByDay = false,
                    returnFromDetails
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - MoveReservationToSales failed for {Customer} at {SaleTime}.", customer, saleTime);
                TempData["ErrorMessage"] = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.");
                return RedirectToAction(nameof(Details), new
                {
                    customer,
                    saleTime,
                    groupByDay = false,
                    isReservation = true,
                    returnFromDetails
                });
            }
        }

        public async Task<IActionResult> Delete(int id, string returnUrl, string returnFromDetails, bool groupByDay = false, DateTime? saleDate = null)
        {
            try
            {
                var prodaja = await _salesRepository.GetByIdAsyncNoTracking(id);

                if (prodaja == null)
                {
                    _logger.LogError("Sales Controller - Delete: Couldn't find a sale with an ID: {id}", id);
                    return NotFound("Sale not found!!! Please try with another one to see if the error keeps happening.");
                }

                ViewBag.ReturnUrl = returnUrl;
                ViewBag.ReturnFromDetails = returnFromDetails;
                ViewBag.IsGroupedByDay = groupByDay;
                ViewBag.SaleDateIso = saleDate?.ToString("o");

                return View(prodaja);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Delete: Error loading delete page for sale with ID: {id}", id);
                ModelState.AddModelError("", "Došlo je do greške prilikom učitavanja podataka o prodaji.");
                return StatusCode(500, "An error occurred while loading Delete page! Please try again.");
            }
        }

        [HttpPost, ActionName("Delete")]
        public async Task<IActionResult> DeleteProdaja(
            int id,
            string returnUrl,
            string CustomerFullName,
            DateTime VrijemeProdaje,
            string returnFromDetails,
            bool groupByDay = false,
            DateTime? saleDate = null)
        {
            try
            {
                var prodaja = await _context.Prodaje
                    .Include(sale => sale.DzakAllocations)
                    .FirstOrDefaultAsync(sale => sale.Id == id);
                if (prodaja == null)
                {
                    _logger.LogError("Sales Controller - DeleteProdaja: Couldn't find a sale with an ID: {id}", id);
                    return NotFound("Sale not found!!! Please try with another one to see if the error keeps happening.");
                }

                var proizvod = await _context.Tepisi
                    .Include(product => product.Dzaks)
                    .FirstOrDefaultAsync(product => product.Id == prodaja.TepihId);
                if (proizvod == null)
                {
                    _logger.LogError("Sales Controller - Delete: Couldn't find a product with an ID: {id}", prodaja.TepihId);
                    return NotFound("Product not found for this sale!!!");
                }

                if (!proizvod.PoMjeri && !proizvod.CreatedForDirectSale)
                {
                    if (prodaja.DzakAllocations.Count > 0)
                    {
                        RestoreDzakSaleAllocations(proizvod, prodaja.DzakAllocations);
                    }
                    else
                    {
                        proizvod.Quantity += prodaja.Quantity;
                    }
                }

                _context.Prodaje.Remove(prodaja);
                await _context.SaveChangesAsync();
                if (proizvod.CreatedForDirectSale)
                {
                    await RemoveDirectSaleProductIfUnusedAsync(proizvod.Id);
                }

                // Safe string parsing
                var splited = returnFromDetails?.Split("/") ?? Array.Empty<string>();

                if (splited.LastOrDefault() == "AllSales")
                {
                    return RedirectToAction("AllSales", "Sales");
                }

                if (splited.Length >= 2 && splited[splited.Length - 2] == "ShowBuys")
                {
                    var buyerId = splited.LastOrDefault();
                    return RedirectToAction("Index", "Buyer", new { id = buyerId });
                }

                return RedirectToAction("Details", new
                {
                    customer = CustomerFullName,
                    saleTime = groupByDay ? (DateTime?)null : VrijemeProdaje,
                    saleDate = groupByDay ? saleDate : null,
                    groupByDay = groupByDay,
                    returnFromDetails = returnFromDetails
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - DeleteProdaja: Error deleting sale with ID: {id}", id);
                ModelState.AddModelError("", "Došlo je do greške prilikom brisanja prodaji.");
                return StatusCode(500, "An error occurred while deleting a sale! Please try again.");
            }
        }

        public async Task<IActionResult> Edit(int id, string? returnUrl, string? returnFromDetails, bool groupByDay = false, DateTime? saleDate = null)
        {
            try
            {
                returnUrl = NormalizeSalesReturnUrl(returnUrl);
                returnFromDetails = NormalizeSalesReturnUrl(returnFromDetails, returnUrl);

                Prodaja prodaja = await _context.Prodaje
                    .AsNoTracking()
                    .Include(sale => sale.DzakAllocations)
                    .FirstOrDefaultAsync(sale => sale.Id == id);
                if (prodaja == null)
                {
                    _logger.LogError("Sales Controller - Edit: Couldn't find a sale with an ID: {id}", id);
                    return NotFound("Sale not found!!! Please try with another one to see if the error keeps happening.");
                };
                Tepih proizvod = await _tepihRepository.GetByIdAsyncNoTracking(prodaja.TepihId);
                if (proizvod == null)
                {
                    _logger.LogError("Sales Controller - Edit: Couldn't find a product with an ID: {id}", prodaja.TepihId);
                    return NotFound("Product not found for this sale!!!");
                }

                var prodajaVM = new EditProdajaViewModel
                {
                    Id = prodaja.Id,
                    TepihId = prodaja.TepihId,
                    CustomerFullName = prodaja.CustomerFullName,
                    Quantity = prodaja.Quantity,
                    VrijemeProdaje = prodaja.VrijemeProdaje,
                    Price = prodaja.Price,
                    DirectSaleOriginalTotal = prodaja.DirectSaleOriginalTotal,
                    TotalPrice = GetSaleTotalPrice(proizvod, prodaja),
                    PerM2 = proizvod.PerM2,
                    PoMjeri = proizvod.PoMjeri,
                    IsDirectSaleProduct = proizvod.CreatedForDirectSale && !proizvod.IsLaterProduct,
                    IsDzakSale = prodaja.DzakAllocations.Count > 0,
                    M2Total = GetSaleM2Total(proizvod, prodaja),
                    Length = GetSaleLength(proizvod, prodaja),
                    Width = GetSaleWidth(proizvod, prodaja),
                    OriginalLength = proizvod.Length,
                    OriginalWidth = proizvod.Width,
                    ConsumedLength = prodaja.ConsumedLength,
                    Prodavac = prodaja.Prodavac,
                    PlannedPaymentType = prodaja.PlannedPaymentType,
                    Rabat = prodaja.Rabat,
                    ProductName = proizvod.Name,
                    HasMatchingProductGroupSales = await HasMatchingProductGroupSalesAsync(
                        prodaja,
                        proizvod,
                        groupByDay,
                        saleDate),
                    ProductModel = proizvod.Model,
                    ProductColor = proizvod.Color
                };
                ViewBag.ReturnUrl = returnUrl;
                ViewBag.ReturnFromDetails = returnFromDetails;
                ViewBag.IsGroupedByDay = groupByDay;
                ViewBag.SaleDateIso = saleDate?.ToString("o");

                return View(prodajaVM);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Edit: Error loading Edit page for a sale with ID: {id}", id);
                ModelState.AddModelError("", "Došlo je do greške prilikom ucitavanja Edit stranice za prodaju.");
                return StatusCode(500, "An error occurred while loading Edit Sale page! Please try again.");
            }

        }

        [HttpPost]
        public async Task<IActionResult> Edit(
            int id,
            EditProdajaViewModel prodajaVM,
            string? returnUrl,
            string? returnFromDetails,
            string? groupByDay = null,
            DateTime? saleDate = null,
            bool applyRabatToProductGroup = false)
        {
            returnUrl = NormalizeSalesReturnUrl(returnUrl);
            returnFromDetails = NormalizeSalesReturnUrl(returnFromDetails, returnUrl);
            var isGroupedByDay = bool.TryParse(groupByDay, out var parsedGroupByDay) && parsedGroupByDay;

            if (!ModelState.IsValid)
            {
                var validationErrors = ModelState
                    .Where(entry => entry.Value?.Errors.Count > 0)
                    .Select(entry => new
                    {
                        Field = entry.Key,
                        Errors = entry.Value!.Errors.Select(error => error.ErrorMessage).ToArray()
                    })
                    .ToList();

                _logger.LogWarning(
                    "Sales Controller - Edit post: validation failed for sale {SaleId}. Errors: {@ValidationErrors}",
                    id,
                    validationErrors);

                ModelState.AddModelError("", "Editovanje prodaje nije uspjelo");
                ViewBag.ReturnUrl = returnUrl;
                ViewBag.ReturnFromDetails = returnFromDetails;
                ViewBag.IsGroupedByDay = isGroupedByDay;
                ViewBag.SaleDateIso = saleDate?.ToString("o");
                return View("Edit", prodajaVM);
            }
            try
            {
                var prodaja = await _salesRepository.GetByIdAsyncNoTracking(id);
                if (prodaja == null)
                {
                    _logger.LogError("Sales Controller - Edit post: Couldn't find a sale with an ID: {id}", id);
                    return NotFound("Sale not found!!! Please try with another one to see if the error keeps happening.");
                };

                var proizvod = await _tepihRepository.GetByIdAsyncNoTracking(prodajaVM.TepihId);
                if (proizvod == null)
                {
                    _logger.LogError("Sales Controller - Edit: Couldn't find a product with an ID: {id}", prodaja.TepihId);
                    return NotFound("Product not found for this sale!!!");
                }

                var isDzakSale = await _context.ProdajaDzakAllocations
                    .AnyAsync(allocation => allocation.ProdajaId == id);

                if (isDzakSale && prodajaVM.Quantity != prodaja.Quantity)
                {
                    ModelState.AddModelError(
                        nameof(EditProdajaViewModel.Quantity),
                        Inventar.Resources.Resource.ResourceManager.GetString("FixedQuantityForSackSale") ??
                        "Quantity for the sack sale is fixed.");
                    prodajaVM.IsDzakSale = true;
                    ViewBag.ReturnUrl = returnUrl;
                    ViewBag.ReturnFromDetails = returnFromDetails;
                    ViewBag.IsGroupedByDay = isGroupedByDay;
                    ViewBag.SaleDateIso = saleDate?.ToString("o");
                    return View("Edit", prodajaVM);
                }

                var prodajaEdit = new Prodaja
                {
                    Id = id,
                    TepihId = prodajaVM.TepihId,
                    CustomerFullName = prodajaVM.CustomerFullName,
                    VrijemeProdaje = prodajaVM.VrijemeProdaje,
                    Quantity = prodajaVM.Quantity,
                    Price = prodajaVM.Price,
                    DirectSaleOriginalTotal = prodaja.DirectSaleOriginalTotal,
                    Prodavac = prodajaVM.Prodavac,
                    PlannedPaymentType = prodajaVM.PlannedPaymentType,
                    Rabat = prodajaVM.Rabat,
                    CustomWidth = prodaja.CustomWidth,
                    CustomLength = prodaja.CustomLength,
                    ConsumedLength = prodaja.ConsumedLength,
                    Disabled = prodaja.Disabled,
                    IsDiaryAlertEligible = prodaja.IsDiaryAlertEligible,
                    IsReservation = prodaja.IsReservation,
                    DailySalesCompletionId = prodaja.DailySalesCompletionId
                };

                _salesRepository.Update(prodajaEdit);
                _businessAuditLogger.LogSaleChanged(prodaja, prodajaEdit);

                var originalRabat = prodaja.Rabat ?? 0m;
                var updatedRabat = prodajaVM.Rabat ?? 0m;
                if (applyRabatToProductGroup && originalRabat != updatedRabat)
                {
                    var matchingSalesQuery = BuildMatchingProductGroupSalesQuery(
                        prodaja,
                        proizvod,
                        isGroupedByDay,
                        saleDate)
                        .Where(sale => sale.Id != id);

                    var matchingSales = await matchingSalesQuery.ToListAsync();
                    foreach (var matchingSale in matchingSales)
                    {
                        matchingSale.Rabat = prodajaVM.Rabat;
                    }

                    await _context.SaveChangesAsync();
                }

                // Adjust product stock if quantity changed
                if (!proizvod.PoMjeri && !proizvod.CreatedForDirectSale && prodajaVM.Quantity > prodaja.Quantity)
                {
                    proizvod.Quantity -= prodajaVM.Quantity - prodaja.Quantity;
                }
                else if (!proizvod.PoMjeri && !proizvod.CreatedForDirectSale && prodajaVM.Quantity < prodaja.Quantity)
                {
                    proizvod.Quantity += prodaja.Quantity - prodajaVM.Quantity;
                }
                _tepihRepository.Update(proizvod);

                TempData["SuccessMessage"] = "Prodaja je uspjesno izmijenjena.";

                return RedirectToAction(nameof(Edit), new
                {
                    id,
                    returnUrl = returnUrl,
                    returnFromDetails = returnFromDetails,
                    groupByDay = isGroupedByDay,
                    saleDate = saleDate
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Edit post: Error editing sale with an ID: {id}", id);
                ViewBag.ReturnUrl = returnUrl;
                ViewBag.ReturnFromDetails = returnFromDetails;
                ViewBag.IsGroupedByDay = isGroupedByDay;
                ViewBag.SaleDateIso = saleDate?.ToString("o");
                return View("Edit", prodajaVM);
            }
        }

        private IQueryable<Prodaja> BuildMatchingProductGroupSalesQuery(
            Prodaja sale,
            Tepih product,
            bool groupByDay,
            DateTime? saleDate)
        {
            var productName = product.Name?.Trim() ?? string.Empty;
            var productNumber = product.ProductNumber?.Trim() ?? string.Empty;
            var matchingSales = _context.Prodaje.Where(candidate =>
                !candidate.Disabled &&
                candidate.CustomerFullName == sale.CustomerFullName &&
                candidate.Tepih.Name.Trim() == productName &&
                candidate.Tepih.ProductNumber.Trim() == productNumber);

            if (groupByDay)
            {
                var dayStart = (saleDate ?? sale.VrijemeProdaje).Date;
                var nextDay = dayStart.AddDays(1);
                return matchingSales.Where(candidate =>
                    candidate.VrijemeProdaje >= dayStart &&
                    candidate.VrijemeProdaje < nextDay);
            }

            return matchingSales.Where(candidate => candidate.VrijemeProdaje == sale.VrijemeProdaje);
        }

        private async Task<bool> HasMatchingProductGroupSalesAsync(
            Prodaja sale,
            Tepih product,
            bool groupByDay,
            DateTime? saleDate)
        {
            return await BuildMatchingProductGroupSalesQuery(sale, product, groupByDay, saleDate)
                .AnyAsync(candidate => candidate.Id != sale.Id);
        }

        [HttpGet]
        public async Task<IActionResult> PrepareReplacementSelection(int saleId, int productId)
        {
            try
            {
                var sale = await _context.Prodaje
                    .Include(item => item.Tepih)
                    .FirstOrDefaultAsync(item => item.Id == saleId && !item.Disabled);

                if (sale == null)
                {
                    return Json(new { success = false, message = "Prodaja nije pronađena." });
                }

                if (!sale.Tepih.CreatedForDirectSale || sale.Tepih.IsLaterProduct)
                {
                    return Json(new { success = false, message = "Zamjena je dostupna samo za proizvod kreiran za direktnu prodaju." });
                }

                var replacementProduct = await _context.Tepisi
                    .FirstOrDefaultAsync(product => product.Id == productId && !product.Disabled && !product.CreatedForDirectSale);

                if (replacementProduct == null)
                {
                    return Json(new { success = false, message = "Proizvod nije pronađen." });
                }

                if (replacementProduct.PoMjeri)
                {
                    return Json(await BuildPoMjeriReplacementPromptAsync(replacementProduct));
                }

                var result = await ApplyDirectSaleReplacementAsync(sale, sale.Tepih, replacementProduct);
                if (result.Success)
                {
                    TempData["SuccessMessage"] = "Proizvod je uspjesno zamijenjen.";
                }
                return Json(new
                {
                    success = result.Success,
                    message = result.Success ? "Proizvod je uspješno zamijenjen." : result.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - PrepareReplacementSelection failed for sale {SaleId} and product {ProductId}", saleId, productId);
                return StatusCode(500, "An error occurred while replacing the product.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> ReplacePlaceholderProduct([FromBody] ReplaceSaleProductRequestViewModel model)
        {
            if (!ModelState.IsValid || !model.CustomLength.HasValue)
            {
                return Json(new { success = false, message = "Unesite ispravne dimenzije." });
            }

            try
            {
                var sale = await _context.Prodaje
                    .Include(item => item.Tepih)
                    .FirstOrDefaultAsync(item => item.Id == model.SaleId && !item.Disabled);

                if (sale == null)
                {
                    return Json(new { success = false, message = "Prodaja nije pronađena." });
                }

                if (!sale.Tepih.CreatedForDirectSale || sale.Tepih.IsLaterProduct)
                {
                    return Json(new { success = false, message = "Zamjena je dostupna samo za proizvod kreiran za direktnu prodaju." });
                }

                var replacementProduct = await _context.Tepisi
                    .FirstOrDefaultAsync(product => product.Id == model.ProductId && !product.Disabled && !product.CreatedForDirectSale);

                if (replacementProduct == null)
                {
                    return Json(new { success = false, message = "Proizvod nije pronađen." });
                }

                var result = await ApplyDirectSaleReplacementAsync(
                    sale,
                    sale.Tepih,
                    replacementProduct,
                    model.CustomWidth,
                    model.CustomLength);

                if (result.Success)
                {
                    TempData["SuccessMessage"] = "Proizvod je uspjesno zamijenjen.";
                }

                return Json(new
                {
                    success = result.Success,
                    message = result.Success ? "Proizvod je uspješno zamijenjen." : result.Message
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - ReplacePlaceholderProduct failed for sale {SaleId} and product {ProductId}", model.SaleId, model.ProductId);
                return StatusCode(500, "An error occurred while replacing the product.");
            }
        }

        [HttpGet]
        public IActionResult PerProducts(string? customerFullName)
        {
            var vm = new PerProductViewModel
            {
                CustomerFullName = customerFullName,
                SalesReport = new List<SalesReportViewModel>(),
            };
            return View(vm);
        }

        [HttpPost]
        public async Task<IActionResult> PerProductsPartial(string? customerFullName, DateTime? startDate, DateTime? endDate, bool grouped)
        {
            List<SalesReportViewModel> salesReport;
            var endDateModified = new DateTime();
            if (endDate != null)
            {
                 endDateModified = endDate.Value.AddHours(23).AddMinutes(59).AddSeconds(59);
            }
            try
            {
                var sales = await (from sale in _context.Prodaje
                                   join product in _context.Tepisi on sale.TepihId equals product.Id
                                   where (string.IsNullOrEmpty(customerFullName) || sale.CustomerFullName == customerFullName)
                                         && (!startDate.HasValue || sale.VrijemeProdaje >= startDate.Value)
                                         && (!endDate.HasValue || sale.VrijemeProdaje <= endDateModified)
                                         && sale.Disabled != true
                                   select new
                                   {
                                       ProductId = product.Id,
                                       product.Name,
                                       product.Model,
                                       product.ProductNumber,
                                       product.Color,
                                       product.PerM2,
                                       product.PoMjeri,
                                       ProductDisabled = product.Disabled,
                                       IsDirectSaleProduct = product.CreatedForDirectSale && !product.IsLaterProduct,
                                       Length = sale.CustomLength ?? product.Length,
                                       Width = sale.CustomWidth ?? product.Width,
                                       sale.Quantity,
                                       sale.Price,
                                       sale.Rabat
                                   }).ToListAsync();

                if (grouped)
                {
                    salesReport = sales
                        .GroupBy(sale => new
                        {
                            sale.Name,
                            sale.Length,
                            sale.Width,
                            sale.ProductNumber,
                            sale.PerM2,
                            sale.PoMjeri,
                            sale.IsDirectSaleProduct,
                            sale.ProductDisabled
                        })
                        .Select(groupedSales => new SalesReportViewModel
                        {
                            Name = groupedSales.Key.Name,
                            Length = groupedSales.Key.Length,
                            Width = groupedSales.Key.Width,
                            Size = FormatSize(groupedSales.Key.Width, groupedSales.Key.Length),
                            ProductNumber = groupedSales.Key.ProductNumber,
                            Price = groupedSales.First().Price,
                            TotalQuantity = groupedSales.Sum(g => g.Quantity),
                            TotalQuantityPerM2 = groupedSales
                                .Where(g => QuantitySplitHelper.IsM2Like(g.PerM2, g.PoMjeri))
                                .Sum(g => g.Quantity),
                            TotalQuantityPerUnit = groupedSales
                                .Where(g => !QuantitySplitHelper.IsM2Like(g.PerM2, g.PoMjeri))
                                .Sum(g => g.Quantity),
                            TotalPrice = groupedSales.Sum(g => GetSaleTotalPrice(g.PerM2, g.PoMjeri, g.Price, g.Width, g.Length, g.Quantity, g.Rabat)),
                            PerM2 = groupedSales.Key.PerM2,
                            PoMjeri = groupedSales.Key.PoMjeri,
                            IsDirectSaleProduct = groupedSales.Key.IsDirectSaleProduct,
                            IsProductDisabled = groupedSales.Key.ProductDisabled
                        })
                        .ToList();
                }
                else
                {
                    salesReport = sales
                        .GroupBy(sale => new
                        {
                            sale.ProductId,
                            sale.Name,
                            sale.Model,
                            sale.ProductNumber,
                            sale.Length,
                            sale.Width,
                            sale.Color,
                            sale.PerM2,
                            sale.PoMjeri,
                            sale.IsDirectSaleProduct,
                            sale.ProductDisabled
                        })
                        .Select(groupedd => new SalesReportViewModel
                        {
                            ProductId = groupedd.Key.ProductId,
                            Name = groupedd.Key.Name,
                            Model = groupedd.Key.Model,
                            ProductNumber = groupedd.Key.ProductNumber,
                            Length = groupedd.Key.Length,
                            Width = groupedd.Key.Width,
                            Size = FormatSize(groupedd.Key.Width, groupedd.Key.Length),
                            Color = groupedd.Key.Color,
                            TotalQuantity = groupedd.Sum(g => g.Quantity),
                            TotalQuantityPerM2 = groupedd
                                .Where(g => QuantitySplitHelper.IsM2Like(g.PerM2, g.PoMjeri))
                                .Sum(g => g.Quantity),
                            TotalQuantityPerUnit = groupedd
                                .Where(g => !QuantitySplitHelper.IsM2Like(g.PerM2, g.PoMjeri))
                                .Sum(g => g.Quantity),
                            TotalPrice = groupedd.Sum(g => GetSaleTotalPrice(g.PerM2, g.PoMjeri, g.Price, g.Width, g.Length, g.Quantity, g.Rabat)),
                            PerM2 = groupedd.Key.PerM2,
                            PoMjeri = groupedd.Key.PoMjeri,
                            IsDirectSaleProduct = groupedd.Key.IsDirectSaleProduct,
                            IsProductDisabled = groupedd.Key.ProductDisabled
                        })
                        .ToList();
                }

                var vm = new PerProductViewModel
                {
                    CustomerFullName = customerFullName,
                    SalesReport = salesReport,
                    IsGrouped = grouped
                };

                if (startDate.HasValue && endDate.HasValue)
                {
                    vm.StartDate = DateOnly.FromDateTime(startDate.Value);
                    vm.EndDate = DateOnly.FromDateTime(endDate.Value);
                }

                return PartialView("_SalesReportTable", vm);

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Per products partial: Error loading per products partial view!");
                return StatusCode(500, "An error occurred while loading Per Products table! Please try again.");
            }
        }

        [HttpGet]
        public IActionResult DetailsUngrouped(
            int productId,
            string productNumber,
            string name,
            string model,
            string size,
            int? length,
            int? width,
            decimal? m2PerProduct,
            string color,
            string? buyer,
            DateTime? startDate,
            DateTime? endDate)
        {
            try
            {
                var entriesQuery = _context.Prodaje.Where(p => p.TepihId == productId && p.Disabled != true);

                if (!string.IsNullOrEmpty(buyer))
                {
                    entriesQuery = entriesQuery.Where(p => p.CustomerFullName == buyer);
                }

                if (startDate.HasValue && endDate.HasValue)
                {
                    entriesQuery = entriesQuery.Where(p => p.VrijemeProdaje.Date >= startDate.Value.Date &&
                                                           p.VrijemeProdaje.Date <= endDate.Value.Date);
                }

                if (length.HasValue && width.HasValue)
                {
                    entriesQuery = entriesQuery.Where(p =>
                        (p.CustomLength ?? p.Tepih.Length) == length &&
                        (p.CustomWidth ?? p.Tepih.Width) == width);
                }

                var entries = entriesQuery.Select(p => new SalesEntryViewModel
                {
                    VrijemeProdaje = p.VrijemeProdaje,
                    CustomerFullName = p.CustomerFullName,
                    ProductId = p.TepihId,
                    ProductNumber = productNumber,
                    Name = name,
                    Model = model,
                    Color = color,
                    Length = p.CustomLength ?? p.Tepih.Length,
                    Width = p.CustomWidth ?? p.Tepih.Width,
                    Price = p.Price,
                    Quantity = p.Quantity,
                    PerM2 = p.Tepih.PerM2,
                    PoMjeri = p.Tepih.PoMjeri,
                    IsDzakSale = p.DzakAllocations.Any(),
                    IsProductDisabled = p.Tepih.Disabled,
                    Rabat = p.Rabat
                }).ToList();

                var labelLength = length ?? entries.FirstOrDefault()?.Length;
                var labelWidth = width ?? entries.FirstOrDefault()?.Width;
                var labelSize = FormatSize(labelWidth, labelLength);
                var labelM2 = entries.FirstOrDefault()?.PerM2 == true
                    ? PoMjeriHelper.CalculateM2PerUnit(true, labelWidth, labelLength)
                    : m2PerProduct;

                var viewModel = new SalesEntryGroupViewModel
                {
                    Grouped = false,
                    Entries = entries,
                    StartDate = startDate,
                    EndDate = endDate,
                    Labels = new LabelsViewModel
                    {
                        ProductId = productId,
                        ProductNumber = productNumber,
                        Name = name,
                        Model = model,
                        Size = string.IsNullOrWhiteSpace(labelSize) ? size : labelSize,
                        M2PerProduct = labelM2,
                        Color = color,
                        CustName = buyer ?? null
                    }
                };

                return View("DetailsUngrouped", viewModel);
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - DetailsUngrouped: Error loading DetailsUngrouped view!");
                return StatusCode(500, "An error occurred while loading Detailed (Ungrouped) sale page! Please try again.");
            }

        }

        [HttpGet]
        public async Task<IActionResult> DetailsGrouped(
            string name,
            int? length,
            int? width,
            string productNumber,
            string? buyer,
            DateTime? startDate,
            DateTime? endDate,
            bool? productDisabled = null)
        {
            try
            {
                var query = _context.Prodaje
    .Where(p => p.Tepih.Name == name &&
                (p.CustomLength ?? p.Tepih.Length) == length &&
                (p.CustomWidth ?? p.Tepih.Width) == width &&
                p.Tepih.ProductNumber == productNumber &&
                p.Disabled != true);

                if (productDisabled.HasValue)
                {
                    query = query.Where(p => p.Tepih.Disabled == productDisabled.Value);
                }

                if (!string.IsNullOrEmpty(buyer))
                {
                    query = query.Where(p => p.CustomerFullName == buyer);
                }

                if (startDate.HasValue && endDate.HasValue)
                {
                    query = query.Where(p => p.VrijemeProdaje.Date >= startDate.Value.Date &&
                                             p.VrijemeProdaje.Date <= endDate.Value.Date);
                }

                var entries = await query.Select(p => new SalesEntryViewModel
                {
                    VrijemeProdaje = p.VrijemeProdaje,
                    CustomerFullName = p.CustomerFullName,
                    ProductId = p.TepihId,
                    Model = p.Tepih.Model,
                    Color = p.Tepih.Color,
                    Length = p.CustomLength ?? p.Tepih.Length,
                    Width = p.CustomWidth ?? p.Tepih.Width,
                    ProductNumber = p.Tepih.ProductNumber,
                    Name = p.Tepih.Name,
                    Price = p.Price,
                    Quantity = p.Quantity,
                    PerM2 = p.Tepih.PerM2,
                    PoMjeri = p.Tepih.PoMjeri,
                    IsDzakSale = p.DzakAllocations.Any(),
                    IsProductDisabled = p.Tepih.Disabled,
                    Rabat = p.Rabat
                }).ToListAsync();

                var labelLength = length ?? entries.FirstOrDefault()?.Length;
                var labelWidth = width ?? entries.FirstOrDefault()?.Width;

                var vm = new SalesEntryGroupViewModel
                {
                    Grouped = true,
                    Entries = entries,
                    StartDate = startDate,
                    EndDate = endDate,
                    Labels = new LabelsViewModel
                    {
                        ProductNumber = productNumber,
                        Name = name,
                        Size = FormatSize(labelWidth, labelLength),
                        M2PerProduct = entries.FirstOrDefault()?.PerM2 == true
                            ? PoMjeriHelper.CalculateM2PerUnit(true, labelWidth, labelLength)
                            : null,
                        CustName = buyer ?? null
                    }
                };

                return View("DetailsGrouped", vm);
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - DetailsGrouped: Error loading DetailsUngrouped view!");
                return StatusCode(500, "An error occurred while loading Detailed (Grouped) sale page! Please try again.");
            }
        }

        [HttpGet]
        [ActionName("PerDay")]
        public async Task<IActionResult> GetPerDay(
            DateTime? startDate,
            DateTime? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            int? rowLimit)
        {
            try
            {
                var viewModel = await BuildPerDayViewModelAsync(
                    startDate,
                    endDate,
                    includeKasmir,
                    includeNagrada,
                    rowLimit);

                if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                {
                    return PartialView("_PerDayResultsPartial", viewModel);
                }

                return View(viewModel);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Per Day: Error loading Diary.");
                return StatusCode(500, "An error occurred while loading Diary. Please try again.");
            }
        }

        [HttpGet]
        public async Task<IActionResult> PerDaySaleDates(int year, int month)
        {
            if (year is < 2000 or > 2100 || month is < 1 or > 12)
            {
                return BadRequest();
            }

            var monthStart = new DateTime(year, month, 1);
            var nextMonthStart = monthStart.AddMonths(1);

            var saleDates = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    sale.VrijemeProdaje >= monthStart &&
                    sale.VrijemeProdaje < nextMonthStart)
                .Select(sale => sale.VrijemeProdaje.Date)
                .Distinct()
                .ToListAsync();

            return Json(saleDates.Select(saleDate => saleDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        [HttpGet]
        public async Task<IActionResult> PotentialEarnings(
            DateTime? startDate,
            DateTime? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? includeUnit,
            bool? includeM2,
            bool submitted = false)
        {
            var defaultStartDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            var selectedStartDate = (startDate ?? defaultStartDate).Date;
            var selectedEndDate = (endDate ?? DateTime.Today).Date;
            var warehouseFilter = submitted
                ? new WarehouseReportFilter(includeKasmir == true, includeNagrada == true)
                : WarehouseReportFilter.All;
            var typeFilter = submitted
                ? NormalizeInventoryTypeFilter(includeUnit == true, includeM2 == true)
                : NormalizeInventoryTypeFilter(null, null);

            var viewModel = new PotentialEarningsViewModel
            {
                StartDate = DateOnly.FromDateTime(selectedStartDate),
                EndDate = DateOnly.FromDateTime(selectedEndDate),
                // The default date range and filters are valid report inputs, so show results immediately.
                IsSubmitted = true,
                IncludeKasmir = warehouseFilter.IncludeKasmir,
                IncludeNagrada = warehouseFilter.IncludeNagrada,
                IncludeUnit = typeFilter.IncludeUnit,
                IncludeM2 = typeFilter.IncludeM2
            };

            if (selectedStartDate > selectedEndDate)
            {
                ModelState.AddModelError(
                    nameof(endDate),
                    GetLocalizedText(
                        "PotentialEarningsInvalidDateRange",
                        "The end date must be on or after the start date."));
                return View(viewModel);
            }

            try
            {
                var filteredProducts = warehouseFilter.ApplyToProducts(_context.Tepisi.AsNoTracking());
                filteredProducts = ApplyInventoryTypeFilter(
                    filteredProducts,
                    typeFilter.IncludeUnit,
                    typeFilter.IncludeM2);
                var exclusiveEndDate = selectedEndDate.AddDays(1);

                var sales = await (from sale in _context.Prodaje.AsNoTracking()
                                   join product in filteredProducts on sale.TepihId equals product.Id
                                   where !sale.Disabled
                                         && sale.VrijemeProdaje >= selectedStartDate
                                         && sale.VrijemeProdaje < exclusiveEndDate
                                   select new PotentialEarningsSaleRow
                                   {
                                       PerM2 = product.PerM2,
                                       PoMjeri = product.PoMjeri,
                                       Width = sale.CustomWidth ?? product.Width,
                                       Length = sale.CustomLength ?? product.Length,
                                       Quantity = sale.Quantity,
                                       Price = sale.Price,
                                       Rabat = sale.Rabat,
                                       DirectSaleOriginalTotal = sale.DirectSaleOriginalTotal
                                   }).ToListAsync();

                var refunds = await _context.CustomerProductRefunds
                    .AsNoTracking()
                    .Where(refund => refund.ReturnedAt >= selectedStartDate &&
                                     refund.ReturnedAt < exclusiveEndDate &&
                                     filteredProducts.Select(product => product.Id).Contains(refund.TepihId))
                    .ToListAsync();

                var totalM2 = sales
                    .Where(sale => QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri))
                    .Sum(sale => PoMjeriHelper.CalculateM2Total(
                        perM2: true,
                        sale.Width,
                        sale.Length,
                        sale.Quantity) ?? 0m);
                var totalQuantityPerM2 = sales
                    .Where(sale => QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri))
                    .Sum(sale => sale.Quantity);
                var totalQuantityPerUnit = sales
                    .Where(sale => !QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri))
                    .Sum(sale => sale.Quantity);
                var actualEarnings = sales.Sum(sale => sale.DirectSaleOriginalTotal ??
                    GetSaleTotalPrice(
                        sale.PerM2,
                        sale.PoMjeri,
                        sale.Price,
                        sale.Width,
                        sale.Length,
                        sale.Quantity,
                        sale.Rabat));
                var possibleEarnings = sales.Sum(sale => InventoryPricingHelper.CalculateLineTotal(
                    sale.PerM2,
                    sale.PoMjeri,
                    sale.Price,
                    sale.Width,
                    sale.Length,
                    sale.Quantity));
                actualEarnings -= refunds.Sum(refund => refund.RefundAmount);
                possibleEarnings -= refunds.Sum(refund => InventoryPricingHelper.CalculateLineTotal(
                    refund.PerM2,
                    refund.PoMjeri,
                    refund.Price,
                    refund.Width,
                    refund.Length,
                    refund.Quantity));

                return View(new PotentialEarningsViewModel
                {
                    StartDate = DateOnly.FromDateTime(selectedStartDate),
                    EndDate = DateOnly.FromDateTime(selectedEndDate),
                    IsSubmitted = true,
                    IncludeKasmir = warehouseFilter.IncludeKasmir,
                    IncludeNagrada = warehouseFilter.IncludeNagrada,
                    IncludeUnit = typeFilter.IncludeUnit,
                    IncludeM2 = typeFilter.IncludeM2,
                    TotalQuantity = totalQuantityPerM2 + totalQuantityPerUnit,
                    TotalQuantityPerM2 = totalQuantityPerM2,
                    TotalQuantityPerUnit = totalQuantityPerUnit,
                    TotalM2 = DecimalPrecision.Round(totalM2),
                    ActualEarnings = DecimalPrecision.Round(actualEarnings),
                    PossibleEarnings = DecimalPrecision.Round(possibleEarnings),
                    HasSales = sales.Count > 0 || refunds.Count > 0
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Potential earnings: Error calculating potential earnings.");
                return StatusCode(500, "An error occurred while calculating potential earnings.");
            }
        }

        [HttpGet]
        public async Task<IActionResult> MonthlyNotice(
            bool? includeKasmir,
            bool? includeNagrada,
            bool? includeUnit,
            bool? includeM2)
        {
            var currentMonthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            var completedMonthStart = currentMonthStart.AddMonths(-1);
            var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            SetMonthlyNoticeFilterViewData(warehouseFilter, typeFilter.IncludeUnit, typeFilter.IncludeM2);

            try
            {
                var filteredInventoryProducts = _context.Tepisi
                    .AsNoTracking()
                    .Where(product => !product.Disabled && !product.CreatedForDirectSale);
                filteredInventoryProducts = warehouseFilter.ApplyToProducts(filteredInventoryProducts);
                filteredInventoryProducts = ApplyInventoryTypeFilter(
                    filteredInventoryProducts,
                    typeFilter.IncludeUnit,
                    typeFilter.IncludeM2);

                var inventoryProducts = await filteredInventoryProducts
                    .Select(product => new
                    {
                        product.Id,
                        ProductNumber = product.ProductNumber ?? string.Empty,
                        ProductName = product.Name ?? string.Empty,
                        product.PerM2,
                        product.PoMjeri
                    })
                    .ToListAsync();

                var completedMonthSales = await (from sale in _context.Prodaje.AsNoTracking()
                                                 join product in filteredInventoryProducts on sale.TepihId equals product.Id
                                                 where !sale.Disabled
                                                       && sale.VrijemeProdaje >= completedMonthStart
                                                       && sale.VrijemeProdaje < currentMonthStart
                                                 select new MonthlyNoticeSaleRow
                                                 {
                                                     ProductId = product.Id,
                                                     PerM2 = product.PerM2,
                                                     PoMjeri = product.PoMjeri,
                                                     Width = sale.CustomWidth ?? product.Width,
                                                     Length = sale.CustomLength ?? product.Length,
                                                     Quantity = sale.Quantity
                                                 }).ToListAsync();

                var salesByProductId = completedMonthSales
                    .GroupBy(sale => sale.ProductId)
                    .ToDictionary(group => group.Key, group => group.ToList());

                var products = inventoryProducts
                    .GroupBy(product => new
                    {
                        ProductNumber = product.ProductNumber.Trim(),
                        ProductName = product.ProductName.Trim()
                    })
                    .Select(group =>
                    {
                        var groupSales = group
                            .SelectMany(product => salesByProductId.TryGetValue(product.Id, out var sales)
                                ? sales
                                : Enumerable.Empty<MonthlyNoticeSaleRow>())
                            .ToList();
                        var m2Sales = groupSales
                            .Where(sale => QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri))
                            .ToList();
                        var unitSales = groupSales
                            .Where(sale => !QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri))
                            .ToList();
                        var m2Total = DecimalPrecision.Round(m2Sales.Sum(sale =>
                            PoMjeriHelper.CalculateM2Total(
                                perM2: true,
                                sale.Width,
                                sale.Length,
                                sale.Quantity) ?? 0m));
                        var quantity = unitSales.Sum(sale => sale.Quantity);

                        return new
                        {
                            group.Key.ProductNumber,
                            group.Key.ProductName,
                            HasM2Products = group.Any(product => QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri)),
                            HasUnitProducts = group.Any(product => !QuantitySplitHelper.IsM2Like(product.PerM2, product.PoMjeri)),
                            M2Total = m2Total,
                            Quantity = quantity
                        };
                    })
                    .Where(group =>
                        group.HasM2Products && group.M2Total < 50m
                        || group.HasUnitProducts && group.Quantity < 50)
                    .OrderBy(group => group.ProductName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(group => group.ProductNumber, ProductNumberNaturalComparer.Instance)
                    .Select(group => new MonthlyNoticeProductViewModel
                    {
                        ProductNumber = group.ProductNumber,
                        ProductName = group.ProductName,
                        M2Total = group.HasM2Products ? group.M2Total : null,
                        Quantity = group.HasUnitProducts ? group.Quantity : null
                    })
                    .ToList();

                return View(new MonthlyNoticeViewModel
                {
                    CompletedMonth = DateOnly.FromDateTime(completedMonthStart),
                    Products = products
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - Monthly notice: Error loading the previous completed month.");
                return StatusCode(500, "An error occurred while loading the monthly notice.");
            }
        }

        private async Task<PerDayViewModel> BuildPerDayViewModelAsync(
            DateTime? startDate,
            DateTime? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            int? rowLimit)
        {
            const int minimumRowLimit = 300;
            var today = DateTime.Today.Date;
            var selectedStartDate = (startDate ?? today).Date;
            var selectedEndDate = (endDate ?? today).Date;
            var requestedRowLimit = Math.Max(rowLimit ?? minimumRowLimit, minimumRowLimit);

            // The range is driven by two client-side pickers, but normalize it here as
            // well so a browser's delayed or incomplete form state cannot break Diary.
            if (selectedStartDate > today)
            {
                selectedStartDate = today;
            }

            if (selectedEndDate > today)
            {
                selectedEndDate = today;
            }

            if (selectedStartDate > selectedEndDate)
            {
                (selectedStartDate, selectedEndDate) = (selectedEndDate, selectedStartDate);
            }

            var warehouseFilter = new WarehouseReportFilter(
                includeKasmir ?? true,
                includeNagrada ?? true);
            var filteredProducts = warehouseFilter.ApplyToProducts(_context.Tepisi.AsNoTracking());
            var exclusiveEndDate = selectedEndDate.AddDays(1);

            var sales = await (from sale in _context.Prodaje.AsNoTracking()
                                   join product in filteredProducts on sale.TepihId equals product.Id
                                   where sale.VrijemeProdaje >= selectedStartDate
                                         && sale.VrijemeProdaje < exclusiveEndDate
                                         && !sale.Disabled
                                   select new PerDaySaleRow
                                   {
                                       SaleDate = sale.VrijemeProdaje.Date,
                                       CustomerFullName = sale.CustomerFullName,
                                        IsDiaryAlertEligible = sale.IsDiaryAlertEligible,
                                        IsTemporaryProduct = product.CreatedForDirectSale && !product.IsLaterProduct,
                                       PerM2 = product.PerM2,
                                       PoMjeri = product.PoMjeri,
                                       Length = sale.CustomLength ?? product.Length,
                                       Width = sale.CustomWidth ?? product.Width,
                                       Quantity = sale.Quantity,
                                       Price = sale.Price,
                                       Rabat = sale.Rabat,
                                       DailySalesCompletionId = sale.DailySalesCompletionId
                                 }).ToListAsync();

            var refunds = await _context.CustomerProductRefunds
                .AsNoTracking()
                .Where(refund => refund.ReturnedAt >= selectedStartDate &&
                                 refund.ReturnedAt < exclusiveEndDate)
                .ToListAsync();
            refunds = refunds
                .Where(refund => MatchesAllSalesWarehouseFilter(
                    refund.Warehouse,
                    warehouseFilter.IncludeKasmir,
                    warehouseFilter.IncludeNagrada))
                .ToList();

            var salesByDate = sales
                .GroupBy(sale => sale.SaleDate)
                .ToDictionary(group => group.Key, group => group.ToList());
            var dailyReports = new List<PerDayDailyReportViewModel>();
            var refundsByDate = refunds
                .GroupBy(refund => refund.ReturnedAt.Date)
                .ToDictionary(group => group.Key, group => group.ToList());

            for (var currentDate = selectedStartDate; currentDate <= selectedEndDate; currentDate = currentDate.AddDays(1))
            {
                var dailySales = salesByDate.TryGetValue(currentDate, out var daySales)
                    ? daySales
                    : new List<PerDaySaleRow>();
                var dailyRefunds = refundsByDate.TryGetValue(currentDate, out var dayRefunds)
                    ? dayRefunds
                    : new List<CustomerProductRefund>();

                var salesByCustomer = dailySales
                    .GroupBy(sale => new PerDayCustomerGroupKey(
                        NormalizeCustomerName(sale.CustomerFullName),
                        sale.DailySalesCompletionId))
                    .ToDictionary(group => group.Key, group => group.ToList());
                var refundsByCustomer = dailyRefunds
                    .GroupBy(refund => new PerDayCustomerGroupKey(
                        NormalizeCustomerName(refund.CustomerFullName),
                        null))
                    .ToDictionary(group => group.Key, group => group.ToList());

                var salesReport = salesByCustomer.Keys
                        .Union(refundsByCustomer.Keys)
                        .Select(customerKey =>
                        {
                            var customerSales = salesByCustomer.GetValueOrDefault(customerKey) ?? new List<PerDaySaleRow>();
                            var customerRefunds = refundsByCustomer.GetValueOrDefault(customerKey) ?? new List<CustomerProductRefund>();
                            var totalSpent = customerSales.Sum(sale =>
                                GetSaleTotalPrice(sale.PerM2, sale.PoMjeri, sale.Price, sale.Width, sale.Length, sale.Quantity, sale.Rabat)) -
                                customerRefunds.Sum(refund => refund.RefundAmount);
                            var hasEligibleSale = customerSales.Any(sale => sale.IsDiaryAlertEligible);
                            var hasZeroPriceProduct = customerSales.Any(sale =>
                                sale.IsDiaryAlertEligible &&
                                GetSaleTotalPrice(sale.PerM2, sale.PoMjeri, sale.Price, sale.Width, sale.Length, sale.Quantity, sale.Rabat) == 0m);
                            var hasTemporaryProduct = customerSales.Any(sale =>
                                sale.IsDiaryAlertEligible && sale.IsTemporaryProduct);

                            return new PerDayCustomersPurchaseSummary
                            {
                                CustomerName = customerSales.FirstOrDefault()?.CustomerFullName ??
                                    customerRefunds.FirstOrDefault()?.CustomerFullName ?? string.Empty,
                                M2Total = customerSales
                                    .Where(sale => QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri))
                                    .Sum(sale => PoMjeriHelper.CalculateM2Total(true, sale.Width, sale.Length, sale.Quantity) ?? 0m),
                                TotalQuantity = customerSales.Sum(sale => sale.Quantity),
                                TotalQuantityPerM2 = customerSales.Where(sale => QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri)).Sum(sale => sale.Quantity),
                                TotalQuantityPerUnit = customerSales.Where(sale => !QuantitySplitHelper.IsM2Like(sale.PerM2, sale.PoMjeri)).Sum(sale => sale.Quantity),
                                TotalSpent = totalSpent,
                                HasZeroTotalSpent = hasEligibleSale && totalSpent == 0m,
                                HasZeroPriceProduct = hasZeroPriceProduct,
                                HasTemporaryProduct = hasTemporaryProduct,
                                DailySalesCompletionId = customerKey.DailySalesCompletionId
                            };
                        })
                        .OrderBy(summary => summary.CustomerName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                if (salesReport.Count == 0)
                {
                    continue;
                }

                dailyReports.Add(new PerDayDailyReportViewModel
                {
                    Date = DateOnly.FromDateTime(currentDate),
                    SalesReport = salesReport,
                    TotalSpentSum = Math.Round(salesReport.Sum(summary => summary.TotalSpent), 2),
                    TotalM2 = Math.Round((decimal)salesReport.Sum(summary => summary.M2Total ?? 0m), 2),
                    TotalQuantity = salesReport.Sum(summary => summary.TotalQuantity),
                    TotalQuantityPerM2 = salesReport.Sum(summary => summary.TotalQuantityPerM2),
                    TotalQuantityPerUnit = salesReport.Sum(summary => summary.TotalQuantityPerUnit)
                });
            }

            var visibleDailyReports = new List<PerDayDailyReportViewModel>();
            var visibleSaleRows = 0;

            foreach (var dailyReport in dailyReports)
            {
                // Keep a full day together so its date and subtotal always match its rows.
                if (visibleDailyReports.Count > 0 &&
                    visibleSaleRows + dailyReport.SalesReport.Count > requestedRowLimit)
                {
                    break;
                }

                visibleDailyReports.Add(dailyReport);
                visibleSaleRows += dailyReport.SalesReport.Count;
            }

            return new PerDayViewModel
            {
                StartDate = DateOnly.FromDateTime(selectedStartDate),
                EndDate = DateOnly.FromDateTime(selectedEndDate),
                IncludeKasmir = warehouseFilter.IncludeKasmir,
                IncludeNagrada = warehouseFilter.IncludeNagrada,
                RequestedRowLimit = requestedRowLimit,
                HasMoreRows = visibleDailyReports.Count < dailyReports.Count,
                DailyReports = visibleDailyReports,
                Warnings = dailyReports
                    .SelectMany(report => report.SalesReport
                        .Where(summary => summary.HasDiaryWarning)
                        .Select(summary => new PerDayWarningViewModel
                        {
                            Date = report.Date,
                            CustomerName = summary.CustomerName,
                            HasZeroTotalSpent = summary.HasZeroTotalSpent,
                            HasZeroPriceProduct = summary.HasZeroPriceProduct,
                            HasTemporaryProduct = summary.HasTemporaryProduct
                        }))
                    .ToList()
            };
        }

        public IActionResult DisableOldYearView()
        {
            return View();
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DisableOldYearRecords()
        {
            int targetYear = DateTime.Now.Year - 2;
            var yearStart = new DateTime(targetYear, 1, 1);
            var nextYearStart = new DateTime(targetYear + 1, 1, 1);

            try
            {
                var oldSales = await _context.Prodaje
                    .Where(p => p.VrijemeProdaje >= yearStart && p.VrijemeProdaje < nextYearStart)
                    .ToListAsync();

                var oldPayments = await _context.Placanja
                    .Where(p => p.PaymentTime >= yearStart && p.PaymentTime < nextYearStart)
                    .ToListAsync();

                oldSales.ForEach(p => p.Disabled = true);
                oldPayments.ForEach(p => p.Disabled = true);

                await _context.SaveChangesAsync();

                TempData["Message"] = @Inventar.Resources.Resource.DeleteRecordsConfirmation + $" {targetYear}.";
                return RedirectToAction("DisableOldYearView");
            }
            catch(Exception ex)
            {
                _logger.LogError(ex, "Sales Controller - DisableOldYearRecords: Error disabling records from 2 year ago!");
                return StatusCode(500, "An error occurred while disabling records from 2 year ago! Please try again.");
            }
        }

        private sealed class MonthlyNoticeSaleRow
        {
            public int ProductId { get; init; }
            public bool PerM2 { get; init; }
            public bool PoMjeri { get; init; }
            public int? Width { get; init; }
            public int? Length { get; init; }
            public int Quantity { get; init; }
        }

        private sealed class PotentialEarningsSaleRow
        {
            public bool PerM2 { get; init; }
            public bool PoMjeri { get; init; }
            public int? Width { get; init; }
            public int? Length { get; init; }
            public int Quantity { get; init; }
            public decimal Price { get; init; }
            public decimal? Rabat { get; init; }
            public decimal? DirectSaleOriginalTotal { get; init; }
        }

        private sealed class PerDaySaleRow
        {
            public DateTime SaleDate { get; init; }
            public string? CustomerFullName { get; init; }
            public bool IsDiaryAlertEligible { get; init; }
            public bool IsTemporaryProduct { get; init; }
            public bool PerM2 { get; init; }
            public bool PoMjeri { get; init; }
            public int? Width { get; init; }
            public int? Length { get; init; }
            public int Quantity { get; init; }
            public decimal Price { get; init; }
            public decimal? Rabat { get; init; }
            public int? DailySalesCompletionId { get; init; }
        }

        private sealed record PerDayCustomerGroupKey(string CustomerNameKey, int? DailySalesCompletionId);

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

        private void SetMonthlyNoticeFilterViewData(
            WarehouseReportFilter warehouseFilter,
            bool includeUnit,
            bool includeM2)
        {
            ViewData["MonthlyNoticeIncludeKasmir"] = warehouseFilter.IncludeKasmir;
            ViewData["MonthlyNoticeIncludeNagrada"] = warehouseFilter.IncludeNagrada;
            ViewData["MonthlyNoticeIncludeUnit"] = includeUnit;
            ViewData["MonthlyNoticeIncludeM2"] = includeM2;
        }

        private IActionResult RedirectToSalesIndex(string? returnUrl)
        {
            return !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)
                ? Redirect(returnUrl)
                : RedirectToAction(nameof(Index));
        }

        private string BuildCurrentSalesLocalUrl()
        {
            var currentUrl = $"{Request.PathBase}{Request.Path}{Request.QueryString}";
            return NormalizeSalesReturnUrl(currentUrl);
        }

        private string NormalizeSalesReturnUrl(string? returnUrl, string? fallback = null)
        {
            fallback ??= Url.Action(nameof(Index), "Sales") ?? "/Sales";
            if (string.IsNullOrWhiteSpace(returnUrl))
            {
                return fallback;
            }

            string? localUrl = null;
            if (Url.IsLocalUrl(returnUrl))
            {
                localUrl = returnUrl;
            }
            else if (Uri.TryCreate(returnUrl, UriKind.Absolute, out var absoluteUrl) &&
                     string.Equals(absoluteUrl.Host, Request.Host.Host, StringComparison.OrdinalIgnoreCase))
            {
                localUrl = $"{absoluteUrl.PathAndQuery}{absoluteUrl.Fragment}";
            }

            if (string.IsNullOrWhiteSpace(localUrl))
            {
                return fallback;
            }

            try
            {
                localUrl = Uri.UnescapeDataString(localUrl);
            }
            catch (UriFormatException)
            {
                return fallback;
            }

            return Url.IsLocalUrl(localUrl) ? localUrl : fallback;
        }

        private static string GetLocalizedText(string key, string fallback)
        {
            return Inventar.Resources.Resource.ResourceManager.GetString(key) ?? fallback;
        }
    }
}
