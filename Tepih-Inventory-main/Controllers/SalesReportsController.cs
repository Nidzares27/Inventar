using ClosedXML.Excel;
using Inventar.Data;
using Inventar.Models;
using Inventar.Utils;
using Inventar.ViewModels.SalesReports;
using iText.IO.Font;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout.Layout;
using iText.Layout;
using iText.Layout.Element;
using iText.Layout.Properties;
using iText.Layout.Renderer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Path = System.IO.Path;
using static iText.Kernel.Font.PdfFontFactory;

namespace Inventar.Controllers
{
    [Authorize(Roles = "admin,superadmin")]
    public class SalesReportsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<SalesReportsController> _logger;

        public SalesReportsController(
            ApplicationDbContext context,
            IWebHostEnvironment env,
            ILogger<SalesReportsController> logger)
        {
            _context = context;
            _env = env;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> ByCode(
            DateTime? startDate,
            DateTime? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? includeUnit,
            bool? includeM2)
        {
            var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            SetWarehouseFilterViewData(warehouseFilter, typeFilter.IncludeUnit, typeFilter.IncludeM2);
            var groups = await BuildCodeReportGroupsAsync(
                startDate: startDate,
                endDate: endDate,
                warehouseFilter: warehouseFilter,
                includeUnit: typeFilter.IncludeUnit,
                includeM2: typeFilter.IncludeM2);

            return View(new SalesPrimaryReportPageViewModel
            {
                Groups = groups,
                Options = groups
                    .Select(group => group.KeyLabel)
                    .ToList(),
                StartDate = startDate,
                EndDate = endDate
            });
        }

        [HttpGet]
        public async Task<IActionResult> BySize(
            DateTime? startDate,
            DateTime? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? includeUnit,
            bool? includeM2)
        {
            var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            SetWarehouseFilterViewData(warehouseFilter, typeFilter.IncludeUnit, typeFilter.IncludeM2);
            var groups = await BuildSizeReportGroupsAsync(
                startDate: startDate,
                endDate: endDate,
                warehouseFilter: warehouseFilter,
                includeUnit: typeFilter.IncludeUnit,
                includeM2: typeFilter.IncludeM2);

            return View(new SalesPrimaryReportPageViewModel
            {
                Groups = groups,
                Options = groups
                    .Select(group => group.KeyLabel)
                    .ToList(),
                StartDate = startDate,
                EndDate = endDate
            });
        }

        [HttpGet]
        public async Task<IActionResult> ByColor(
            DateTime? startDate,
            DateTime? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? includeUnit,
            bool? includeM2)
        {
            var warehouseFilter = WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada);
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);
            SetWarehouseFilterViewData(warehouseFilter, typeFilter.IncludeUnit, typeFilter.IncludeM2);
            var groups = await BuildColorReportGroupsAsync(
                startDate: startDate,
                endDate: endDate,
                warehouseFilter: warehouseFilter,
                includeUnit: typeFilter.IncludeUnit,
                includeM2: typeFilter.IncludeM2);

            return View(new SalesColorReportPageViewModel
            {
                Groups = groups,
                ColorOptions = groups
                    .Select(group => group.Color)
                    .ToList(),
                StartDate = startDate,
                EndDate = endDate
            });
        }

        [HttpPost]
        public async Task<IActionResult> ExportCodeReportPdf([FromBody] SalesPrimaryReportExportRequest request)
        {
            if (request == null || request.Keys.Count == 0)
            {
                return BadRequest("No product numbers were provided for PDF export.");
            }

            try
            {
                var groups = await BuildCodeReportGroupsAsync(
                    request.Keys,
                    request.StartDate,
                    request.EndDate,
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                if (groups.Count == 0)
                {
                    return BadRequest("No grouped rows were found for the requested export.");
                }

                var heading = BuildHeadingWithReportFilters(
                    BuildHeadingWithPeriod(
                        @Inventar.Resources.Resource.ReportByProductNumber,
                        request.StartDate,
                        request.EndDate),
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                var fileName = request.UseCustomTable
                    ? "NovaTabela_Izvjestaj_po_sifri.pdf"
                    : "Izvjestaj_po_sifri.pdf";

                return File(GeneratePrimaryReportPdf(groups, heading, @Inventar.Resources.Resource.ProductNumber), "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting sales code report PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> ExportCodeReportExcel([FromBody] SalesPrimaryReportExportRequest request)
        {
            if (request == null || request.Keys.Count == 0)
            {
                return BadRequest("No product numbers were provided for Excel export.");
            }

            try
            {
                var groups = await BuildCodeReportGroupsAsync(
                    request.Keys,
                    request.StartDate,
                    request.EndDate,
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                if (groups.Count == 0)
                {
                    return BadRequest("No grouped rows were found for the requested export.");
                }

                var heading = BuildHeadingWithReportFilters(
                    BuildHeadingWithPeriod(
                        @Inventar.Resources.Resource.ReportByProductNumber,
                        request.StartDate,
                        request.EndDate),
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                var fileName = request.UseCustomTable
                    ? "NovaTabela_Izvjestaj_po_sifri.xlsx"
                    : "Izvjestaj_po_sifri.xlsx";

                return File(
                    GeneratePrimaryReportExcel(groups, heading, @Inventar.Resources.Resource.ProductNumber, "Izvjestaj po sifri"),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting sales code report Excel.");
                return StatusCode(500, "An error occurred while generating the Excel file.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> ExportCodeByProductNumberExcel([FromBody] SalesPrimaryReportExportRequest request)
        {
            if (request == null || request.Keys.Count == 0)
            {
                return BadRequest("No product numbers were provided for Excel export.");
            }

            try
            {
                var warehouseFilter = WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada);
                var groups = await BuildCodeReportGroupsAsync(
                    request.Keys,
                    request.StartDate,
                    request.EndDate,
                    warehouseFilter,
                    request.IncludeUnit,
                    request.IncludeM2);
                if (groups.Count == 0)
                {
                    return BadRequest("No grouped rows were found for the requested export.");
                }

                var heading = BuildHeadingWithReportFilters(
                    BuildHeadingWithPeriod(
                        @Inventar.Resources.Resource.ReportByProductNumber,
                        request.StartDate,
                        request.EndDate),
                    warehouseFilter,
                    request.IncludeUnit,
                    request.IncludeM2);

                return File(
                    GenerateCodeByProductNumberExcel(groups, heading),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    "Izvjestaj_po_sifri_m2_i_kolicina.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting sales product-number summary Excel report.");
                return StatusCode(500, "An error occurred while generating the Excel file.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> ExportSizeReportPdf([FromBody] SalesPrimaryReportExportRequest request)
        {
            if (request == null || request.Keys.Count == 0)
            {
                return BadRequest("No sizes were provided for PDF export.");
            }

            try
            {
                var groups = await BuildSizeReportGroupsAsync(
                    request.Keys,
                    request.StartDate,
                    request.EndDate,
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                if (groups.Count == 0)
                {
                    return BadRequest("No grouped rows were found for the requested export.");
                }

                var heading = BuildHeadingWithReportFilters(
                    BuildHeadingWithPeriod(
                        @Inventar.Resources.Resource.ReportBySize,
                        request.StartDate,
                        request.EndDate),
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                var fileName = request.UseCustomTable
                    ? "NovaTabela_Izvjestaj_po_velicini_prodaje.pdf"
                    : "Izvjestaj_po_velicini_prodaje.pdf";

                return File(GeneratePrimaryReportPdf(groups, heading, @Inventar.Resources.Resource.Size), "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting sales size report PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> ExportSizeReportExcel([FromBody] SalesPrimaryReportExportRequest request)
        {
            if (request == null || request.Keys.Count == 0)
            {
                return BadRequest("No sizes were provided for Excel export.");
            }

            try
            {
                var groups = await BuildSizeReportGroupsAsync(
                    request.Keys,
                    request.StartDate,
                    request.EndDate,
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                if (groups.Count == 0)
                {
                    return BadRequest("No grouped rows were found for the requested export.");
                }

                var heading = BuildHeadingWithReportFilters(
                    BuildHeadingWithPeriod(
                        @Inventar.Resources.Resource.ReportBySize,
                        request.StartDate,
                        request.EndDate),
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                var fileName = request.UseCustomTable
                    ? "NovaTabela_Izvjestaj_po_velicini_prodaje.xlsx"
                    : "Izvjestaj_po_velicini_prodaje.xlsx";

                return File(
                    GeneratePrimaryReportExcel(groups, heading, @Inventar.Resources.Resource.Size, "Izvjestaj po velicini"),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting sales size report Excel.");
                return StatusCode(500, "An error occurred while generating the Excel file.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> ExportColorReportPdf([FromBody] SalesColorReportExportRequest request)
        {
            if (request == null || request.Colors.Count == 0)
            {
                return BadRequest("No colors were provided for PDF export.");
            }

            try
            {
                var groups = await BuildColorReportGroupsAsync(
                    request.Colors,
                    request.StartDate,
                    request.EndDate,
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                if (groups.Count == 0)
                {
                    return BadRequest("No grouped rows were found for the requested export.");
                }

                var heading = BuildHeadingWithReportFilters(
                    BuildHeadingWithPeriod(
                        @Inventar.Resources.Resource.ReportByColor,
                        request.StartDate,
                        request.EndDate),
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                var fileName = request.UseCustomTable
                    ? "NovaTabela_Izvjestaj_po_boji_prodaje.pdf"
                    : "Izvjestaj_po_boji_prodaje.pdf";

                return File(GenerateColorReportPdf(groups, heading), "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting sales color report PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> ExportColorReportExcel([FromBody] SalesColorReportExportRequest request)
        {
            if (request == null || request.Colors.Count == 0)
            {
                return BadRequest("No colors were provided for Excel export.");
            }

            try
            {
                var groups = await BuildColorReportGroupsAsync(
                    request.Colors,
                    request.StartDate,
                    request.EndDate,
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                if (groups.Count == 0)
                {
                    return BadRequest("No grouped rows were found for the requested export.");
                }

                var heading = BuildHeadingWithReportFilters(
                    BuildHeadingWithPeriod(
                        @Inventar.Resources.Resource.ReportByColor,
                        request.StartDate,
                        request.EndDate),
                    WarehouseReportFilter.FromInputs(request.IncludeKasmir, request.IncludeNagrada),
                    request.IncludeUnit,
                    request.IncludeM2);
                var fileName = request.UseCustomTable
                    ? "NovaTabela_Izvjestaj_po_boji_prodaje.xlsx"
                    : "Izvjestaj_po_boji_prodaje.xlsx";

                return File(
                    GenerateColorReportExcel(groups, heading),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting sales color report Excel.");
                return StatusCode(500, "An error occurred while generating the Excel file.");
            }
        }

        private async Task<List<SalesPrimaryReportGroupViewModel>> BuildCodeReportGroupsAsync(
            IReadOnlyCollection<string>? selectedProductNumbers = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            WarehouseReportFilter? warehouseFilter = null,
            bool includeUnit = true,
            bool includeM2 = true)
        {
            var rows = await GetActiveSaleRowsAsync(startDate, endDate, warehouseFilter, includeUnit, includeM2);
            var selected = NormalizeSelection(selectedProductNumbers);

            return rows
                .GroupBy(item => BuildProductNumberLabel(item.ProductNumber), StringComparer.OrdinalIgnoreCase)
                .Where(group => IsSelected(group.Key, selected))
                .OrderBy(group => group.Key, ProductNumberNaturalComparer.Instance)
                .Select(group => new SalesPrimaryReportGroupViewModel
                {
                    KeyLabel = group.Key,
                    ProductRows = group
                        .GroupBy(item => new { Name = BuildProductNameLabel(item.ProductName).ToUpperInvariant(), item.ProductDisabled })
                        .OrderBy(nameGroup => nameGroup.Key.Name, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(nameGroup => nameGroup.Key.ProductDisabled)
                        .Select(nameGroup => new SalesProductSummaryViewModel
                        {
                            ProductName = BuildProductNameLabel(nameGroup.First().ProductName),
                            IsProductDisabled = nameGroup.Key.ProductDisabled,
                            TotalM2 = Math.Round(nameGroup.Sum(CalculateItemM2Total), 2),
                            TotalQuantity = nameGroup.Sum(item => item.Quantity),
                            TotalQuantityPerM2 = nameGroup.Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity),
                            TotalQuantityPerUnit = nameGroup.Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity)
                        })
                        .ToList(),
                    TotalM2 = Math.Round(group.Sum(CalculateItemM2Total), 2),
                    TotalQuantity = group.Sum(item => item.Quantity),
                    TotalQuantityPerM2 = group.Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity),
                    TotalQuantityPerUnit = group.Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity)
                })
                .ToList();
        }

        private async Task<List<SalesPrimaryReportGroupViewModel>> BuildSizeReportGroupsAsync(
            IReadOnlyCollection<string>? selectedSizes = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            WarehouseReportFilter? warehouseFilter = null,
            bool includeUnit = true,
            bool includeM2 = true)
        {
            var rows = await GetActiveSaleRowsAsync(startDate, endDate, warehouseFilter, includeUnit, includeM2);
            var selected = NormalizeSelection(selectedSizes);
            return rows
                .GroupBy(item => new
                {
                    Label = BuildSizeLabel(item.Width, item.Length),
                    SortWidth = item.Width ?? int.MaxValue,
                    SortLength = item.Length ?? int.MaxValue
                })
                .Where(group => IsSelected(group.Key.Label, selected))
                .OrderBy(group => group.Key.SortWidth)
                .ThenBy(group => group.Key.SortLength)
                .ThenBy(group => group.Key.Label, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new SalesPrimaryReportGroupViewModel
                {
                    KeyLabel = group.Key.Label,
                    ProductRows = group
                        .GroupBy(item => new { Name = BuildReportProductNameLabel(item).ToUpperInvariant(), item.ProductDisabled })
                        .OrderBy(nameGroup => nameGroup.Key.Name, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(nameGroup => nameGroup.Key.ProductDisabled)
                        .Select(nameGroup => new SalesProductSummaryViewModel
                        {
                            ProductName = BuildReportProductNameLabel(nameGroup.First()),
                            IsProductDisabled = nameGroup.Key.ProductDisabled,
                            TotalM2 = Math.Round(nameGroup.Sum(CalculateItemM2Total), 2),
                            TotalQuantity = nameGroup.Sum(item => item.Quantity),
                            TotalQuantityPerM2 = nameGroup.Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity),
                            TotalQuantityPerUnit = nameGroup.Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity)
                        })
                        .ToList(),
                    TotalM2 = Math.Round(group.Sum(CalculateItemM2Total), 2),
                    TotalQuantity = group.Sum(item => item.Quantity),
                    TotalQuantityPerM2 = group.Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity),
                    TotalQuantityPerUnit = group.Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity)
                })
                .ToList();
        }

        private async Task<List<SalesColorReportGroupViewModel>> BuildColorReportGroupsAsync(
            IReadOnlyCollection<string>? selectedColors = null,
            DateTime? startDate = null,
            DateTime? endDate = null,
            WarehouseReportFilter? warehouseFilter = null,
            bool includeUnit = true,
            bool includeM2 = true)
        {
            var rows = await GetActiveSaleRowsAsync(startDate, endDate, warehouseFilter, includeUnit, includeM2);
            var selected = NormalizeSelection(selectedColors);
            return rows
                .GroupBy(item => BuildColorLabel(item.Color), StringComparer.OrdinalIgnoreCase)
                .Where(group => IsSelected(group.Key, selected))
                .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new SalesColorReportGroupViewModel
                {
                    Color = group.Key,
                    ProductGroups = group
                        .GroupBy(
                            BuildReportProductNameLabel,
                            StringComparer.OrdinalIgnoreCase)
                        .OrderBy(nameGroup => nameGroup.Key, StringComparer.CurrentCultureIgnoreCase)
                        .Select(nameGroup => new SalesColorReportProductGroupViewModel
                        {
                            ProductName = nameGroup.Key,
                            SizeRows = nameGroup
                                .GroupBy(item => new { item.Width, item.Length, item.ProductDisabled })
                                .OrderBy(sizeGroup => sizeGroup.Key.Width ?? int.MaxValue)
                                .ThenBy(sizeGroup => sizeGroup.Key.Length ?? int.MaxValue)
                                .ThenBy(sizeGroup => sizeGroup.Key.ProductDisabled)
                                .Select(sizeGroup => new SalesColorReportSizeSummaryViewModel
                                {
                                    SizeLabel = BuildSizeLabel(sizeGroup.Key.Width, sizeGroup.Key.Length),
                                    IsProductDisabled = sizeGroup.Key.ProductDisabled,
                                    TotalM2 = Math.Round(sizeGroup.Sum(CalculateItemM2Total), 2),
                                    TotalQuantity = sizeGroup.Sum(item => item.Quantity),
                                    TotalQuantityPerM2 = sizeGroup.Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity),
                                    TotalQuantityPerUnit = sizeGroup.Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity)
                                })
                                .ToList(),
                            TotalM2 = Math.Round(nameGroup.Sum(CalculateItemM2Total), 2),
                            TotalQuantity = nameGroup.Sum(item => item.Quantity),
                            TotalQuantityPerM2 = nameGroup.Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity),
                            TotalQuantityPerUnit = nameGroup.Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity)
                        })
                        .ToList(),
                    TotalM2 = Math.Round(group.Sum(CalculateItemM2Total), 2),
                    TotalQuantity = group.Sum(item => item.Quantity),
                    TotalQuantityPerM2 = group.Where(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity),
                    TotalQuantityPerUnit = group.Where(item => !QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri)).Sum(item => item.Quantity)
                })
                .ToList();
        }

        private void SetWarehouseFilterViewData(
            WarehouseReportFilter warehouseFilter,
            bool? includeUnit = null,
            bool? includeM2 = null)
        {
            ViewData["WarehouseReportIncludeKasmir"] = warehouseFilter.IncludeKasmir;
            ViewData["WarehouseReportIncludeNagrada"] = warehouseFilter.IncludeNagrada;

            if (includeUnit.HasValue && includeM2.HasValue)
            {
                ViewData["WarehouseReportShowProductTypeFilters"] = true;
                ViewData["WarehouseReportIncludeUnit"] = includeUnit.Value;
                ViewData["WarehouseReportIncludeM2"] = includeM2.Value;
            }
        }

        private static string BuildHeadingWithWarehouseFilter(string heading, WarehouseReportFilter warehouseFilter)
        {
            var warehouseLabel = @Inventar.Resources.Resource.ResourceManager.GetString("Warehouse") ?? "Warehouse";
            return ReportExportHeading.Combine(heading, warehouseFilter.ToDisplayLabel(warehouseLabel));
        }

        private static string BuildHeadingWithReportFilters(
            string heading,
            WarehouseReportFilter warehouseFilter,
            bool includeUnit,
            bool includeM2)
        {
            if (!includeUnit && !includeM2)
            {
                includeUnit = true;
                includeM2 = true;
            }

            var resourceManager = @Inventar.Resources.Resource.ResourceManager;
            var typeLabel = resourceManager.GetString("Type") ?? "Type";
            var unitLabel = resourceManager.GetString("Unit") ?? "unit";
            var warehouseLabel = resourceManager.GetString("Warehouse") ?? "Warehouse";
            var selectedTypes = new List<string>();

            if (includeUnit)
            {
                selectedTypes.Add(unitLabel);
            }

            if (includeM2)
            {
                selectedTypes.Add("m²");
            }

            var productTypeSummary = string.Concat(typeLabel, ": ", string.Join(" & ", selectedTypes));
            return ReportExportHeading.Combine(
                heading,
                productTypeSummary,
                warehouseFilter.ToDisplayLabel(warehouseLabel));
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

        private async Task<List<SaleReportRow>> GetActiveSaleRowsAsync(
            DateTime? startDate = null,
            DateTime? endDate = null,
            WarehouseReportFilter? warehouseFilter = null,
            bool includeUnit = true,
            bool includeM2 = true)
        {
            var normalizedStartDate = startDate?.Date;
            var normalizedEndDateExclusive = endDate?.Date.AddDays(1);
            var filter = warehouseFilter ?? WarehouseReportFilter.All;
            var typeFilter = NormalizeInventoryTypeFilter(includeUnit, includeM2);

            var salesQuery = from sale in _context.Prodaje.AsNoTracking()
                             join product in _context.Tepisi.AsNoTracking() on sale.TepihId equals product.Id
                             where !sale.Disabled
                                   && !string.IsNullOrWhiteSpace(product.Name)
                                   && (!normalizedStartDate.HasValue || sale.VrijemeProdaje >= normalizedStartDate.Value)
                                   && (!normalizedEndDateExclusive.HasValue || sale.VrijemeProdaje < normalizedEndDateExclusive.Value)
                             select new { Sale = sale, Product = product };

            if (filter.IncludeKasmir && !filter.IncludeNagrada)
            {
                salesQuery = salesQuery.Where(item => item.Product.Warehouse == Tepih.KasmirWarehouseValue);
            }
            else if (!filter.IncludeKasmir && filter.IncludeNagrada)
            {
                salesQuery = salesQuery.Where(item => item.Product.Warehouse == Tepih.NagradaWarehouseValue);
            }
            else if (!filter.IncludeKasmir && !filter.IncludeNagrada)
            {
                salesQuery = salesQuery.Where(item => item.Product.Warehouse == null || item.Product.Warehouse == string.Empty);
            }

            if (!typeFilter.IncludeUnit || !typeFilter.IncludeM2)
            {
                salesQuery = typeFilter.IncludeM2
                    ? salesQuery.Where(item => item.Product.PerM2 || item.Product.PoMjeri)
                    : salesQuery.Where(item => !item.Product.PerM2 && !item.Product.PoMjeri);
            }

            return await salesQuery
                .Select(item => new SaleReportRow
                {
                    ProductNumber = item.Product.ProductNumber,
                    ProductName = item.Product.Name,
                    Width = item.Sale.CustomWidth ?? item.Product.Width,
                    Length = item.Sale.CustomLength ?? item.Product.Length,
                    Color = item.Product.Color,
                    Quantity = item.Sale.Quantity,
                    PerM2 = item.Product.PerM2,
                    PoMjeri = item.Product.PoMjeri,
                    ProductDisabled = item.Product.Disabled
                })
                .ToListAsync();
        }

        private byte[] GeneratePrimaryReportPdf(
            IReadOnlyList<SalesPrimaryReportGroupViewModel> groups,
            string heading,
            string firstColumnHeader)
        {
            using var ms = new MemoryStream();
            using var writer = new PdfWriter(ms);
            using var pdf = new PdfDocument(writer);
            var pageSize = PageSize.A4.Rotate();
            using var document = new Document(pdf, pageSize);
            var pdfFont = GetPdfFont();

            document.SetMargins(20, 20, 20, 20);
            document.SetFont(pdfFont);
            document.SetFontSize(10);
            ExportPrintDateHelper.AddPdfHeader(pdf, pdfFont);
            AddPdfHeading(document, heading);

            if (groups.Count == 0)
            {
                document.Add(new Paragraph("Nema podataka za prikaz."));
                document.Close();
                return ms.ToArray();
            }

            var rows = BuildPrimaryReportPdfRows(groups);
            RenderPaginatedFourColumnReportPdf(
                document,
                pageSize,
                pdfFont,
                heading,
                rows,
                new float[] { 2.5f, 4.3f, 1.6f, 1.6f },
                firstColumnHeader,
                @Inventar.Resources.Resource.Name,
                @Inventar.Resources.Resource.Quantity,
                @Inventar.Resources.Resource.M2Total);

            document.Close();
            return ms.ToArray();
        }

        private byte[] GenerateColorReportPdf(
            IReadOnlyList<SalesColorReportGroupViewModel> groups,
            string heading)
        {
            using var ms = new MemoryStream();
            using var writer = new PdfWriter(ms);
            using var pdf = new PdfDocument(writer);
            var pageSize = PageSize.A4.Rotate();
            using var document = new Document(pdf, pageSize);
            var pdfFont = GetPdfFont();

            document.SetMargins(20, 20, 20, 20);
            document.SetFont(pdfFont);
            document.SetFontSize(10);
            ExportPrintDateHelper.AddPdfHeader(pdf, pdfFont);
            AddPdfHeading(document, heading);

            if (groups.Count == 0)
            {
                document.Add(new Paragraph("Nema podataka za prikaz."));
                document.Close();
                return ms.ToArray();
            }

            var rows = BuildColorReportPdfRows(groups);
            RenderPaginatedFiveColumnReportPdf(
                document,
                pageSize,
                pdfFont,
                heading,
                rows,
                new float[] { 2.2f, 3.8f, 2.0f, 1.5f, 1.5f },
                @Inventar.Resources.Resource.Color,
                @Inventar.Resources.Resource.Name,
                @Inventar.Resources.Resource.Size,
                @Inventar.Resources.Resource.Quantity,
                @Inventar.Resources.Resource.M2Total);

            document.Close();
            return ms.ToArray();
        }

        private byte[] GeneratePrimaryReportExcel(
            IReadOnlyList<SalesPrimaryReportGroupViewModel> groups,
            string heading,
            string firstColumnHeader,
            string sheetName)
        {
            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add(sheetName);
            const int perM2HelperColumn = 5;
            const int perUnitHelperColumn = 6;

            SetReportWorksheetHeading(worksheet, 4, heading);

            var headerRow = 3;
            SetSheetHeaders(worksheet, headerRow, firstColumnHeader, @Inventar.Resources.Resource.Name, @Inventar.Resources.Resource.Quantity, @Inventar.Resources.Resource.M2Total);
            worksheet.SheetView.FreezeRows(headerRow);
            worksheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;

            var currentRow = headerRow + 1;
            var groupTotalRows = new List<int>();

            foreach (var group in groups)
            {
                var dataRows = group.ProductRows.Count == 0
                    ? new List<SalesProductSummaryViewModel>
                    {
                        new()
                        {
                            ProductName = "-",
                            TotalM2 = group.TotalM2,
                            TotalQuantity = group.TotalQuantity,
                            TotalQuantityPerM2 = group.TotalQuantityPerM2,
                            TotalQuantityPerUnit = group.TotalQuantityPerUnit
                        }
                    }
                    : group.ProductRows;

                var groupStartRow = currentRow;

                foreach (var productRow in dataRows)
                {
                    worksheet.Cell(currentRow, 2).Value = productRow.ProductName;
                    SetExcelQuantityDisplay(
                        worksheet.Cell(currentRow, 3),
                        productRow.TotalQuantity,
                        productRow.TotalQuantityPerM2,
                        productRow.TotalQuantityPerUnit);
                    worksheet.Cell(currentRow, 4).Value = productRow.TotalM2;
                    worksheet.Cell(currentRow, 4).Style.NumberFormat.Format = "0.00";
                    SetExcelQuantityHelperValues(
                        worksheet,
                        currentRow,
                        perM2HelperColumn,
                        perUnitHelperColumn,
                        productRow.TotalQuantityPerM2,
                        productRow.TotalQuantityPerUnit);
                    currentRow++;
                }

                worksheet.Cell(currentRow, 2).Value = @Inventar.Resources.Resource.Total;
                SetExcelQuantityDisplay(
                    worksheet.Cell(currentRow, 3),
                    group.TotalQuantity,
                    group.TotalQuantityPerM2,
                    group.TotalQuantityPerUnit);
                worksheet.Cell(currentRow, 4).FormulaA1 = BuildRangeSumFormula(4, groupStartRow, currentRow - 1);
                worksheet.Cell(currentRow, 4).Style.NumberFormat.Format = "0.00";
                SetExcelQuantityHelperFormulas(
                    worksheet,
                    currentRow,
                    perM2HelperColumn,
                    perUnitHelperColumn,
                    BuildRangeSumFormula(perM2HelperColumn, groupStartRow, currentRow - 1),
                    BuildRangeSumFormula(perUnitHelperColumn, groupStartRow, currentRow - 1));
                StyleTotalRow(worksheet.Range(currentRow, 2, currentRow, 4));
                groupTotalRows.Add(currentRow);

                worksheet.Range(groupStartRow, 1, currentRow, 1).Merge().Value = group.KeyLabel;
                StyleMergedLabelCell(worksheet.Range(groupStartRow, 1, currentRow, 1));
                currentRow++;
            }

            currentRow = AppendExcelSplitOverallRows(
                worksheet,
                currentRow,
                2,
                3,
                4,
                perM2HelperColumn,
                perUnitHelperColumn,
                groupTotalRows);

            FinalizeSimpleWorksheet(worksheet, Math.Max(currentRow, headerRow), 4);
            worksheet.Column(1).Width = 20;
            worksheet.Column(2).Width = 28;
            worksheet.Column(3).Width = 15;
            worksheet.Column(4).Width = 14;
            worksheet.Column(perM2HelperColumn).Hide();
            worksheet.Column(perUnitHelperColumn).Hide();

            using var stream = new MemoryStream();
            ExcelColumnSizing.FitVisibleColumns(workbook);
            workbook.SaveAs(stream);
            return stream.ToArray();
        }

        private byte[] GenerateCodeByProductNumberExcel(
            IReadOnlyList<SalesPrimaryReportGroupViewModel> groups,
            string heading)
        {
            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Po sifri proizvoda");
            const int m2ProductNumberColumn = 1;
            const int m2TotalColumn = 2;
            const int spacerColumn = 3;
            const int unitProductNumberColumn = 4;
            const int unitQuantityColumn = 5;
            const int headerRow = 3;

            var m2Groups = groups
                .Where(group => group.TotalQuantityPerM2 != 0 || group.TotalM2 != 0)
                .ToList();
            var unitGroups = groups
                .Where(group => group.TotalQuantityPerUnit != 0)
                .ToList();

            SetReportWorksheetHeading(worksheet, unitQuantityColumn, heading);
            SetSheetHeaders(
                worksheet,
                headerRow,
                m2ProductNumberColumn,
                @Inventar.Resources.Resource.ProductNumber,
                "m²");
            SetSheetHeaders(
                worksheet,
                headerRow,
                unitProductNumberColumn,
                @Inventar.Resources.Resource.ProductNumber,
                @Inventar.Resources.Resource.Quantity);
            worksheet.SheetView.FreezeRows(headerRow);
            worksheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;

            var m2FirstDataRow = headerRow + 1;
            for (var index = 0; index < m2Groups.Count; index++)
            {
                var row = m2FirstDataRow + index;
                worksheet.Cell(row, m2ProductNumberColumn).Value = m2Groups[index].KeyLabel;
                worksheet.Cell(row, m2TotalColumn).Value = m2Groups[index].TotalM2;
                worksheet.Cell(row, m2TotalColumn).Style.NumberFormat.Format = "0.00";
            }

            var m2TotalRow = m2FirstDataRow + m2Groups.Count;
            worksheet.Cell(m2TotalRow, m2ProductNumberColumn).Value = @Inventar.Resources.Resource.Total;
            worksheet.Cell(m2TotalRow, m2TotalColumn).FormulaA1 = BuildRangeSumFormula(
                m2TotalColumn,
                m2FirstDataRow,
                m2TotalRow - 1);
            worksheet.Cell(m2TotalRow, m2TotalColumn).Style.NumberFormat.Format = "0.00";
            StyleTotalRow(worksheet.Range(m2TotalRow, m2ProductNumberColumn, m2TotalRow, m2TotalColumn));

            var unitFirstDataRow = headerRow + 1;
            for (var index = 0; index < unitGroups.Count; index++)
            {
                var row = unitFirstDataRow + index;
                worksheet.Cell(row, unitProductNumberColumn).Value = unitGroups[index].KeyLabel;
                worksheet.Cell(row, unitQuantityColumn).Value = unitGroups[index].TotalQuantityPerUnit;
                worksheet.Cell(row, unitQuantityColumn).Style.NumberFormat.Format = "0";
            }

            var unitTotalRow = unitFirstDataRow + unitGroups.Count;
            worksheet.Cell(unitTotalRow, unitProductNumberColumn).Value = @Inventar.Resources.Resource.Total;
            worksheet.Cell(unitTotalRow, unitQuantityColumn).FormulaA1 = BuildRangeSumFormula(
                unitQuantityColumn,
                unitFirstDataRow,
                unitTotalRow - 1);
            worksheet.Cell(unitTotalRow, unitQuantityColumn).Style.NumberFormat.Format = "0";
            StyleTotalRow(worksheet.Range(unitTotalRow, unitProductNumberColumn, unitTotalRow, unitQuantityColumn));

            StyleWorksheetTable(worksheet.Range(headerRow, m2ProductNumberColumn, m2TotalRow, m2TotalColumn));
            StyleWorksheetTable(worksheet.Range(headerRow, unitProductNumberColumn, unitTotalRow, unitQuantityColumn));
            worksheet.Column(m2ProductNumberColumn).Width = 20;
            worksheet.Column(m2TotalColumn).Width = 14;
            worksheet.Column(spacerColumn).Width = 3;
            worksheet.Column(unitProductNumberColumn).Width = 20;
            worksheet.Column(unitQuantityColumn).Width = 14;

            using var stream = new MemoryStream();
            ExcelColumnSizing.FitVisibleColumns(workbook);
            workbook.SaveAs(stream);
            return stream.ToArray();
        }

        private byte[] GenerateColorReportExcel(
            IReadOnlyList<SalesColorReportGroupViewModel> groups,
            string heading)
        {
            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add(@Inventar.Resources.Resource.ReportByColor);
            const int perM2HelperColumn = 6;
            const int perUnitHelperColumn = 7;

            SetReportWorksheetHeading(worksheet, 5, heading);

            var headerRow = 3;
            SetSheetHeaders(worksheet, headerRow, @Inventar.Resources.Resource.Color, @Inventar.Resources.Resource.Name, @Inventar.Resources.Resource.Size, @Inventar.Resources.Resource.Quantity, @Inventar.Resources.Resource.M2Total);
            worksheet.SheetView.FreezeRows(headerRow);
            worksheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;

            var currentRow = headerRow + 1;
            var colorTotalRows = new List<int>();

            foreach (var colorGroup in groups)
            {
                var colorStartRow = currentRow;
                var productTotalRows = new List<int>();

                foreach (var productGroup in colorGroup.ProductGroups)
                {
                    var sizeRows = productGroup.SizeRows.Count == 0
                        ? new List<SalesColorReportSizeSummaryViewModel>
                        {
                            new()
                            {
                                SizeLabel = "-",
                                TotalM2 = productGroup.TotalM2,
                                TotalQuantity = productGroup.TotalQuantity,
                                TotalQuantityPerM2 = productGroup.TotalQuantityPerM2,
                                TotalQuantityPerUnit = productGroup.TotalQuantityPerUnit
                            }
                        }
                        : productGroup.SizeRows;

                    var productStartRow = currentRow;

                    foreach (var sizeRow in sizeRows)
                    {
                        worksheet.Cell(currentRow, 3).Value = sizeRow.SizeLabel;
                        SetExcelQuantityDisplay(
                            worksheet.Cell(currentRow, 4),
                            sizeRow.TotalQuantity,
                            sizeRow.TotalQuantityPerM2,
                            sizeRow.TotalQuantityPerUnit);
                        worksheet.Cell(currentRow, 5).Value = sizeRow.TotalM2;
                        worksheet.Cell(currentRow, 5).Style.NumberFormat.Format = "0.00";
                        SetExcelQuantityHelperValues(
                            worksheet,
                            currentRow,
                            perM2HelperColumn,
                            perUnitHelperColumn,
                            sizeRow.TotalQuantityPerM2,
                            sizeRow.TotalQuantityPerUnit);
                        currentRow++;
                    }

                    worksheet.Cell(currentRow, 3).Value = @Inventar.Resources.Resource.Total;
                    SetExcelQuantityDisplay(
                        worksheet.Cell(currentRow, 4),
                        productGroup.TotalQuantity,
                        productGroup.TotalQuantityPerM2,
                        productGroup.TotalQuantityPerUnit);
                    worksheet.Cell(currentRow, 5).FormulaA1 = BuildRangeSumFormula(5, productStartRow, currentRow - 1);
                    worksheet.Cell(currentRow, 5).Style.NumberFormat.Format = "0.00";
                    SetExcelQuantityHelperFormulas(
                        worksheet,
                        currentRow,
                        perM2HelperColumn,
                        perUnitHelperColumn,
                        BuildRangeSumFormula(perM2HelperColumn, productStartRow, currentRow - 1),
                        BuildRangeSumFormula(perUnitHelperColumn, productStartRow, currentRow - 1));
                    StyleSubtotalRow(worksheet.Range(currentRow, 3, currentRow, 5));
                    productTotalRows.Add(currentRow);

                    worksheet.Range(productStartRow, 2, currentRow, 2).Merge().Value = productGroup.ProductName;
                    StyleMergedLabelCell(worksheet.Range(productStartRow, 2, currentRow, 2));
                    currentRow++;
                }

                worksheet.Cell(currentRow, 2).Value = @Inventar.Resources.Resource.Total;
                SetExcelQuantityDisplay(
                    worksheet.Cell(currentRow, 4),
                    colorGroup.TotalQuantity,
                    colorGroup.TotalQuantityPerM2,
                    colorGroup.TotalQuantityPerUnit);
                worksheet.Cell(currentRow, 5).FormulaA1 = BuildRowsSumFormula(5, productTotalRows);
                worksheet.Cell(currentRow, 5).Style.NumberFormat.Format = "0.00";
                SetExcelQuantityHelperFormulas(
                    worksheet,
                    currentRow,
                    perM2HelperColumn,
                    perUnitHelperColumn,
                    BuildRowsSumFormula(perM2HelperColumn, productTotalRows),
                    BuildRowsSumFormula(perUnitHelperColumn, productTotalRows));
                StyleTotalRow(worksheet.Range(currentRow, 2, currentRow, 5));
                colorTotalRows.Add(currentRow);

                worksheet.Range(colorStartRow, 1, currentRow, 1).Merge().Value = colorGroup.Color;
                StyleMergedLabelCell(worksheet.Range(colorStartRow, 1, currentRow, 1));
                currentRow++;
            }

            currentRow = AppendExcelSplitOverallRows(
                worksheet,
                currentRow,
                3,
                4,
                5,
                perM2HelperColumn,
                perUnitHelperColumn,
                colorTotalRows);

            FinalizeSimpleWorksheet(worksheet, Math.Max(currentRow, headerRow), 5);
            worksheet.Column(1).Width = 18;
            worksheet.Column(2).Width = 24;
            worksheet.Column(3).Width = 18;
            worksheet.Column(4).Width = 15;
            worksheet.Column(5).Width = 14;
            worksheet.Column(perM2HelperColumn).Hide();
            worksheet.Column(perUnitHelperColumn).Hide();

            using var stream = new MemoryStream();
            ExcelColumnSizing.FitVisibleColumns(workbook);
            workbook.SaveAs(stream);
            return stream.ToArray();
        }

        private void AddPrimaryGroupToPdfTable(Table table, SalesPrimaryReportGroupViewModel group)
        {
            var productRows = group.ProductRows.Count == 0
                ? new List<SalesProductSummaryViewModel>
                {
                    new()
                    {
                        ProductName = "-",
                        TotalM2 = group.TotalM2,
                        TotalQuantity = group.TotalQuantity,
                        TotalQuantityPerM2 = group.TotalQuantityPerM2,
                        TotalQuantityPerUnit = group.TotalQuantityPerUnit
                    }
                }
                : group.ProductRows;

            foreach (var productRow in productRows)
            {
                table.AddCell(CreatePdfBodyCell(group.KeyLabel));
                table.AddCell(CreatePdfBodyCell(productRow.ProductName));
                table.AddCell(CreatePdfBodyCell(QuantitySplitHelper.FormatDisplayText(productRow.TotalQuantity, productRow.TotalQuantityPerM2, productRow.TotalQuantityPerUnit)));
                table.AddCell(CreatePdfBodyCell(productRow.TotalM2.ToString("0.00")));
            }

            table.AddCell(CreatePdfTotalCell(group.KeyLabel));
            table.AddCell(CreatePdfTotalCell(@Inventar.Resources.Resource.Total));
            table.AddCell(CreatePdfTotalCell(QuantitySplitHelper.FormatDisplayText(group.TotalQuantity, group.TotalQuantityPerM2, group.TotalQuantityPerUnit)));
            table.AddCell(CreatePdfTotalCell(group.TotalM2.ToString("0.00")));
        }

        private void AddColorGroupToPdfTable(Table table, SalesColorReportGroupViewModel group)
        {
            foreach (var productGroup in group.ProductGroups)
            {
                var sizeRows = GetSafeColorSizeRows(productGroup);

                foreach (var sizeRow in sizeRows)
                {
                    table.AddCell(CreatePdfBodyCell(group.Color));
                    table.AddCell(CreatePdfBodyCell(productGroup.ProductName));
                    table.AddCell(CreatePdfBodyCell(sizeRow.SizeLabel));
                    table.AddCell(CreatePdfBodyCell(QuantitySplitHelper.FormatDisplayText(sizeRow.TotalQuantity, sizeRow.TotalQuantityPerM2, sizeRow.TotalQuantityPerUnit)));
                    table.AddCell(CreatePdfBodyCell(sizeRow.TotalM2.ToString("0.00")));
                }

                table.AddCell(CreatePdfSubtotalCell(group.Color));
                table.AddCell(CreatePdfSubtotalCell(productGroup.ProductName));
                table.AddCell(CreatePdfSubtotalCell(@Inventar.Resources.Resource.Total));
                table.AddCell(CreatePdfSubtotalCell(QuantitySplitHelper.FormatDisplayText(productGroup.TotalQuantity, productGroup.TotalQuantityPerM2, productGroup.TotalQuantityPerUnit)));
                table.AddCell(CreatePdfSubtotalCell(productGroup.TotalM2.ToString("0.00")));
            }

            table.AddCell(CreatePdfTotalCell(group.Color));
            table.AddCell(CreatePdfTotalCell(@Inventar.Resources.Resource.Total, 2));
            table.AddCell(CreatePdfTotalCell(QuantitySplitHelper.FormatDisplayText(group.TotalQuantity, group.TotalQuantityPerM2, group.TotalQuantityPerUnit)));
            table.AddCell(CreatePdfTotalCell(group.TotalM2.ToString("0.00")));
        }

        private List<FourColumnPdfRow> BuildPrimaryReportPdfRows(IReadOnlyList<SalesPrimaryReportGroupViewModel> groups)
        {
            var rows = new List<FourColumnPdfRow>();

            foreach (var group in groups)
            {
                var productRows = group.ProductRows.Count == 0
                    ? new List<SalesProductSummaryViewModel>
                    {
                        new()
                        {
                            ProductName = "-",
                            TotalM2 = group.TotalM2,
                            TotalQuantity = group.TotalQuantity
                        }
                    }
                    : group.ProductRows;

                rows.AddRange(productRows.Select(productRow => new FourColumnPdfRow
                {
                    GroupLabel = group.KeyLabel,
                    SecondColumnText = productRow.ProductName,
                    QuantityText = QuantitySplitHelper.FormatDisplayText(productRow.TotalQuantity, productRow.TotalQuantityPerM2, productRow.TotalQuantityPerUnit),
                    M2Text = productRow.TotalM2.ToString("0.00"),
                    QuantityPerM2 = productRow.TotalQuantityPerM2,
                    QuantityPerUnit = productRow.TotalQuantityPerUnit,
                    Kind = FourColumnPdfRowKind.Data
                }));

                rows.Add(new FourColumnPdfRow
                {
                    GroupLabel = group.KeyLabel,
                    SecondColumnText = @Inventar.Resources.Resource.Total,
                    QuantityText = QuantitySplitHelper.FormatDisplayText(group.TotalQuantity, group.TotalQuantityPerM2, group.TotalQuantityPerUnit),
                    M2Text = group.TotalM2.ToString("0.00"),
                    QuantityPerM2 = group.TotalQuantityPerM2,
                    QuantityPerUnit = group.TotalQuantityPerUnit,
                    Kind = FourColumnPdfRowKind.Total
                });
            }

            rows.Add(new FourColumnPdfRow
            {
                GroupLabel = $"{@Inventar.Resources.Resource.TotalQuantity} ({@Inventar.Resources.Resource.PerM2})",
                QuantityText = groups.Sum(group => group.TotalQuantityPerM2).ToString(),
                QuantityPerM2 = groups.Sum(group => group.TotalQuantityPerM2),
                Kind = FourColumnPdfRowKind.GrandTotalPerM2
            });

            rows.Add(new FourColumnPdfRow
            {
                GroupLabel = $"{@Inventar.Resources.Resource.TotalQuantity} ({@Inventar.Resources.Resource.PerUnit})",
                QuantityText = groups.Sum(group => group.TotalQuantityPerUnit).ToString(),
                QuantityPerUnit = groups.Sum(group => group.TotalQuantityPerUnit),
                Kind = FourColumnPdfRowKind.GrandTotalPerUnit
            });

            rows.Add(new FourColumnPdfRow
            {
                GroupLabel = $"{@Inventar.Resources.Resource.Total}:",
                QuantityText = (groups.Sum(group => group.TotalQuantityPerM2) + groups.Sum(group => group.TotalQuantityPerUnit)).ToString(),
                M2Text = groups.Sum(group => group.TotalM2).ToString("0.00"),
                Kind = FourColumnPdfRowKind.GrandTotal
            });

            return rows;
        }

        private List<FiveColumnPdfRow> BuildColorReportPdfRows(IReadOnlyList<SalesColorReportGroupViewModel> groups)
        {
            var rows = new List<FiveColumnPdfRow>();

            foreach (var colorGroup in groups)
            {
                foreach (var productGroup in colorGroup.ProductGroups)
                {
                    var sizeRows = GetSafeColorSizeRows(productGroup);

                    rows.AddRange(sizeRows.Select(sizeRow => new FiveColumnPdfRow
                    {
                        FirstColumnText = colorGroup.Color,
                        SecondColumnText = productGroup.ProductName,
                        ThirdColumnText = sizeRow.SizeLabel,
                        QuantityText = QuantitySplitHelper.FormatDisplayText(sizeRow.TotalQuantity, sizeRow.TotalQuantityPerM2, sizeRow.TotalQuantityPerUnit),
                        M2Text = sizeRow.TotalM2.ToString("0.00"),
                        QuantityPerM2 = sizeRow.TotalQuantityPerM2,
                        QuantityPerUnit = sizeRow.TotalQuantityPerUnit,
                        Kind = FiveColumnPdfRowKind.Data
                    }));

                    rows.Add(new FiveColumnPdfRow
                    {
                        FirstColumnText = colorGroup.Color,
                        SecondColumnText = productGroup.ProductName,
                        ThirdColumnText = @Inventar.Resources.Resource.Total,
                        QuantityText = QuantitySplitHelper.FormatDisplayText(productGroup.TotalQuantity, productGroup.TotalQuantityPerM2, productGroup.TotalQuantityPerUnit),
                        M2Text = productGroup.TotalM2.ToString("0.00"),
                        QuantityPerM2 = productGroup.TotalQuantityPerM2,
                        QuantityPerUnit = productGroup.TotalQuantityPerUnit,
                        Kind = FiveColumnPdfRowKind.ProductSubtotal
                    });
                }

                rows.Add(new FiveColumnPdfRow
                {
                    FirstColumnText = colorGroup.Color,
                    ThirdColumnText = @Inventar.Resources.Resource.Total,
                    QuantityText = QuantitySplitHelper.FormatDisplayText(colorGroup.TotalQuantity, colorGroup.TotalQuantityPerM2, colorGroup.TotalQuantityPerUnit),
                    M2Text = colorGroup.TotalM2.ToString("0.00"),
                    QuantityPerM2 = colorGroup.TotalQuantityPerM2,
                    QuantityPerUnit = colorGroup.TotalQuantityPerUnit,
                    Kind = FiveColumnPdfRowKind.GroupTotal
                });
            }

            rows.Add(new FiveColumnPdfRow
            {
                ThirdColumnText = $"{@Inventar.Resources.Resource.TotalQuantity} ({@Inventar.Resources.Resource.PerM2})",
                QuantityText = groups.Sum(group => group.TotalQuantityPerM2).ToString(),
                QuantityPerM2 = groups.Sum(group => group.TotalQuantityPerM2),
                Kind = FiveColumnPdfRowKind.GrandTotalPerM2
            });

            rows.Add(new FiveColumnPdfRow
            {
                ThirdColumnText = $"{@Inventar.Resources.Resource.TotalQuantity} ({@Inventar.Resources.Resource.PerUnit})",
                QuantityText = groups.Sum(group => group.TotalQuantityPerUnit).ToString(),
                QuantityPerUnit = groups.Sum(group => group.TotalQuantityPerUnit),
                Kind = FiveColumnPdfRowKind.GrandTotalPerUnit
            });

            rows.Add(new FiveColumnPdfRow
            {
                ThirdColumnText = $"{@Inventar.Resources.Resource.Total}:",
                QuantityText = (groups.Sum(group => group.TotalQuantityPerM2) + groups.Sum(group => group.TotalQuantityPerUnit)).ToString(),
                M2Text = groups.Sum(group => group.TotalM2).ToString("0.00"),
                Kind = FiveColumnPdfRowKind.GrandTotal
            });

            return rows;
        }

        private void RenderPaginatedFourColumnReportPdf(
            Document document,
            PageSize pageSize,
            PdfFont font,
            string heading,
            IReadOnlyList<FourColumnPdfRow> rows,
            float[] widths,
            params string[] headers)
        {
            var usableWidth = pageSize.GetWidth() - document.GetLeftMargin() - document.GetRightMargin();
            var fullPageHeight = pageSize.GetHeight() - document.GetTopMargin() - document.GetBottomMargin();
            var firstPageHeight = Math.Max(80f, fullPageHeight - MeasureHeadingHeight(document, font, heading, usableWidth, fullPageHeight) - 6f);
            var rowIndex = 0;
            var isFirstPage = true;

            while (rowIndex < rows.Count)
            {
                var availableHeight = isFirstPage ? firstPageHeight : fullPageHeight;
                var rowsToTake = FindMaxFourColumnRowsThatFit(document, font, rows, rowIndex, usableWidth, availableHeight, widths, headers);

                if (rowsToTake <= 0)
                {
                    if (isFirstPage)
                    {
                        document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
                        isFirstPage = false;
                        continue;
                    }

                    rowsToTake = 1;
                }

                document.Add(BuildFourColumnChunkTable(font, rows, rowIndex, rowsToTake, widths, headers));
                rowIndex += rowsToTake;

                if (rowIndex < rows.Count)
                {
                    document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
                    isFirstPage = false;
                }
            }
        }

        private void RenderPaginatedFiveColumnReportPdf(
            Document document,
            PageSize pageSize,
            PdfFont font,
            string heading,
            IReadOnlyList<FiveColumnPdfRow> rows,
            float[] widths,
            params string[] headers)
        {
            var usableWidth = pageSize.GetWidth() - document.GetLeftMargin() - document.GetRightMargin();
            var fullPageHeight = pageSize.GetHeight() - document.GetTopMargin() - document.GetBottomMargin();
            var firstPageHeight = Math.Max(80f, fullPageHeight - MeasureHeadingHeight(document, font, heading, usableWidth, fullPageHeight) - 6f);
            var rowIndex = 0;
            var isFirstPage = true;

            while (rowIndex < rows.Count)
            {
                var availableHeight = isFirstPage ? firstPageHeight : fullPageHeight;
                var rowsToTake = FindMaxFiveColumnRowsThatFit(document, font, rows, rowIndex, usableWidth, availableHeight, widths, headers);

                if (rowsToTake <= 0)
                {
                    if (isFirstPage)
                    {
                        document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
                        isFirstPage = false;
                        continue;
                    }

                    rowsToTake = 1;
                }

                document.Add(BuildFiveColumnChunkTable(font, rows, rowIndex, rowsToTake, widths, headers));
                rowIndex += rowsToTake;

                if (rowIndex < rows.Count)
                {
                    document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
                    isFirstPage = false;
                }
            }
        }

        private int FindMaxFourColumnRowsThatFit(
            Document document,
            PdfFont font,
            IReadOnlyList<FourColumnPdfRow> rows,
            int startIndex,
            float usableWidth,
            float availableHeight,
            float[] widths,
            string[] headers)
        {
            var low = 1;
            var high = rows.Count - startIndex;
            var best = 0;

            while (low <= high)
            {
                var mid = (low + high) / 2;
                var table = BuildFourColumnChunkTable(font, rows, startIndex, mid, widths, headers);

                if (DoesTableFit(document, table, usableWidth, availableHeight))
                {
                    best = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return best;
        }

        private int FindMaxFiveColumnRowsThatFit(
            Document document,
            PdfFont font,
            IReadOnlyList<FiveColumnPdfRow> rows,
            int startIndex,
            float usableWidth,
            float availableHeight,
            float[] widths,
            string[] headers)
        {
            var low = 1;
            var high = rows.Count - startIndex;
            var best = 0;

            while (low <= high)
            {
                var mid = (low + high) / 2;
                var table = BuildFiveColumnChunkTable(font, rows, startIndex, mid, widths, headers);

                if (DoesTableFit(document, table, usableWidth, availableHeight))
                {
                    best = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return best;
        }

        private Table BuildFourColumnChunkTable(
            PdfFont font,
            IReadOnlyList<FourColumnPdfRow> rows,
            int startIndex,
            int count,
            float[] widths,
            params string[] headers)
        {
            var endIndex = Math.Min(startIndex + count, rows.Count);
            var table = CreatePdfTable(widths, headers)
                .SetFont(font)
                .SetFontSize(10);

            var index = startIndex;
            while (index < endIndex)
            {
                var row = rows[index];
                if (IsFourColumnGrandSummaryRow(row.Kind))
                {
                    var isOverallRow = row.Kind == FourColumnPdfRowKind.GrandTotal;
                    table.AddCell(isOverallRow
                        ? CreatePdfGrandTotalCell(row.GroupLabel, 2)
                        : CreatePdfSplitSummaryCell(row.GroupLabel, 2));
                    table.AddCell(isOverallRow
                        ? CreatePdfQuantityGrandTotalCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit)
                        : CreatePdfQuantitySplitSummaryCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit));
                    table.AddCell(isOverallRow
                        ? CreatePdfGrandTotalCell(row.M2Text)
                        : CreatePdfSplitSummaryCell(row.M2Text));
                    index++;
                    continue;
                }

                var rowspan = 1;
                while (index + rowspan < endIndex
                    && !IsFourColumnGrandSummaryRow(rows[index + rowspan].Kind)
                    && string.Equals(rows[index + rowspan].GroupLabel, row.GroupLabel, StringComparison.OrdinalIgnoreCase))
                {
                    rowspan++;
                }

                table.AddCell(CreatePdfBodyCell(row.GroupLabel, rowspan));

                for (var offset = 0; offset < rowspan; offset++)
                {
                    AddFourColumnChunkRowCells(table, rows[index + offset]);
                }

                index += rowspan;
            }

            return table;
        }

        private void AddFourColumnChunkRowCells(Table table, FourColumnPdfRow row)
        {
            if (row.Kind == FourColumnPdfRowKind.Total)
            {
                table.AddCell(CreatePdfTotalCell(row.SecondColumnText));
                table.AddCell(CreatePdfQuantityTotalCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit));
                table.AddCell(CreatePdfTotalCell(row.M2Text));
                return;
            }

            table.AddCell(CreatePdfBodyCell(row.SecondColumnText));
            table.AddCell(CreatePdfQuantityBodyCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit));
            table.AddCell(CreatePdfBodyCell(row.M2Text));
        }

        private Table BuildFiveColumnChunkTable(
            PdfFont font,
            IReadOnlyList<FiveColumnPdfRow> rows,
            int startIndex,
            int count,
            float[] widths,
            params string[] headers)
        {
            var endIndex = Math.Min(startIndex + count, rows.Count);
            var table = CreatePdfTable(widths, headers)
                .SetFont(font)
                .SetFontSize(10);

            var index = startIndex;
            while (index < endIndex)
            {
                var row = rows[index];
                if (IsFiveColumnGrandSummaryRow(row.Kind))
                {
                    var isOverallRow = row.Kind == FiveColumnPdfRowKind.GrandTotal;
                    table.AddCell(isOverallRow
                        ? CreatePdfGrandTotalCell(row.ThirdColumnText, 3)
                        : CreatePdfSplitSummaryCell(row.ThirdColumnText, 3));
                    table.AddCell(isOverallRow
                        ? CreatePdfQuantityGrandTotalCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit)
                        : CreatePdfQuantitySplitSummaryCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit));
                    table.AddCell(isOverallRow
                        ? CreatePdfGrandTotalCell(row.M2Text)
                        : CreatePdfSplitSummaryCell(row.M2Text));
                    index++;
                    continue;
                }

                var colorRowspan = 1;
                while (index + colorRowspan < endIndex
                    && !IsFiveColumnGrandSummaryRow(rows[index + colorRowspan].Kind)
                    && string.Equals(rows[index + colorRowspan].FirstColumnText, row.FirstColumnText, StringComparison.OrdinalIgnoreCase))
                {
                    colorRowspan++;
                }

                table.AddCell(CreatePdfBodyCell(row.FirstColumnText, colorRowspan));

                var colorBlockEnd = index + colorRowspan;
                var innerIndex = index;
                while (innerIndex < colorBlockEnd)
                {
                    var innerRow = rows[innerIndex];
                    if (innerRow.Kind == FiveColumnPdfRowKind.GroupTotal)
                    {
                        table.AddCell(CreatePdfTotalCell(innerRow.ThirdColumnText, 2));
                        table.AddCell(CreatePdfQuantityTotalCell(innerRow.QuantityText, innerRow.QuantityPerM2, innerRow.QuantityPerUnit));
                        table.AddCell(CreatePdfTotalCell(innerRow.M2Text));
                        innerIndex++;
                        continue;
                    }

                    var productRowspan = 1;
                    while (innerIndex + productRowspan < colorBlockEnd
                        && rows[innerIndex + productRowspan].Kind != FiveColumnPdfRowKind.GroupTotal
                        && string.Equals(rows[innerIndex + productRowspan].SecondColumnText, innerRow.SecondColumnText, StringComparison.OrdinalIgnoreCase))
                    {
                        productRowspan++;
                    }

                    table.AddCell(CreatePdfBodyCell(innerRow.SecondColumnText ?? "-", productRowspan));

                    for (var offset = 0; offset < productRowspan; offset++)
                    {
                        AddFiveColumnChunkRowCells(table, rows[innerIndex + offset]);
                    }

                    innerIndex += productRowspan;
                }

                index = colorBlockEnd;
            }

            return table;
        }

        private void AddFiveColumnChunkRowCells(Table table, FiveColumnPdfRow row)
        {
            if (row.Kind == FiveColumnPdfRowKind.ProductSubtotal)
            {
                table.AddCell(CreatePdfSubtotalCell(row.ThirdColumnText));
                table.AddCell(CreatePdfQuantitySubtotalCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit));
                table.AddCell(CreatePdfSubtotalCell(row.M2Text));
                return;
            }

            table.AddCell(CreatePdfBodyCell(row.ThirdColumnText));
            table.AddCell(CreatePdfQuantityBodyCell(row.QuantityText, row.QuantityPerM2, row.QuantityPerUnit));
            table.AddCell(CreatePdfBodyCell(row.M2Text));
        }

        private bool DoesTableFit(Document document, Table table, float usableWidth, float availableHeight)
        {
            var renderer = table.CreateRendererSubTree();
            renderer.SetParent(new DocumentRenderer(document));

            var layoutResult = renderer.Layout(new LayoutContext(
                new LayoutArea(1, new Rectangle(0, 0, usableWidth, availableHeight))));

            return layoutResult.GetStatus() == LayoutResult.FULL;
        }

        private float MeasureHeadingHeight(Document document, PdfFont font, string heading, float usableWidth, float availableHeight)
        {
            var exportHeading = ReportExportHeading.Parse(heading);
            IRenderer renderer;

            if (!exportHeading.HasFilterSummary)
            {
                renderer = new Paragraph(exportHeading.Title)
                    .SetFont(font)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(13)
                    .SetMarginBottom(12)
                    .CreateRendererSubTree();
            }
            else
            {
                renderer = CreatePdfHeadingTable(exportHeading, font)
                    .SetMarginBottom(12)
                    .CreateRendererSubTree();
            }
            renderer.SetParent(new DocumentRenderer(document));

            var layoutResult = renderer.Layout(new LayoutContext(
                new LayoutArea(1, new Rectangle(0, 0, usableWidth, availableHeight))));

            return layoutResult.GetOccupiedArea()?.GetBBox().GetHeight() ?? 0f;
        }

        private sealed class FourColumnPdfRow
        {
            public string GroupLabel { get; set; } = string.Empty;
            public string SecondColumnText { get; set; } = string.Empty;
            public string QuantityText { get; set; } = string.Empty;
            public string M2Text { get; set; } = string.Empty;
            public int QuantityPerM2 { get; set; }
            public int QuantityPerUnit { get; set; }
            public FourColumnPdfRowKind Kind { get; set; }
        }

        private enum FourColumnPdfRowKind
        {
            Data,
            Total,
            GrandTotalPerM2,
            GrandTotalPerUnit,
            GrandTotal
        }

        private sealed class FiveColumnPdfRow
        {
            public string FirstColumnText { get; set; } = string.Empty;
            public string? SecondColumnText { get; set; }
            public string ThirdColumnText { get; set; } = string.Empty;
            public string QuantityText { get; set; } = string.Empty;
            public string M2Text { get; set; } = string.Empty;
            public int QuantityPerM2 { get; set; }
            public int QuantityPerUnit { get; set; }
            public FiveColumnPdfRowKind Kind { get; set; }
        }

        private enum FiveColumnPdfRowKind
        {
            Data,
            ProductSubtotal,
            GroupTotal,
            GrandTotalPerM2,
            GrandTotalPerUnit,
            GrandTotal
        }

        private void AddPdfGrandTotalRow(Table table, string label, int labelColSpan, string primaryValue, string secondaryValue)
        {
            table.AddCell(CreatePdfGrandTotalCell(label, labelColSpan));
            table.AddCell(CreatePdfGrandTotalCell(primaryValue));
            table.AddCell(CreatePdfGrandTotalCell(secondaryValue));
        }

        private static bool IsFourColumnGrandSummaryRow(FourColumnPdfRowKind kind)
        {
            return kind is FourColumnPdfRowKind.GrandTotalPerM2
                or FourColumnPdfRowKind.GrandTotalPerUnit
                or FourColumnPdfRowKind.GrandTotal;
        }

        private static bool IsFiveColumnGrandSummaryRow(FiveColumnPdfRowKind kind)
        {
            return kind is FiveColumnPdfRowKind.GrandTotalPerM2
                or FiveColumnPdfRowKind.GrandTotalPerUnit
                or FiveColumnPdfRowKind.GrandTotal;
        }

        private static List<SalesColorReportSizeSummaryViewModel> GetSafeColorSizeRows(SalesColorReportProductGroupViewModel productGroup)
        {
            return productGroup.SizeRows.Count == 0
                ? new List<SalesColorReportSizeSummaryViewModel>
                {
                    new()
                    {
                        SizeLabel = "-",
                        TotalM2 = productGroup.TotalM2,
                        TotalQuantity = productGroup.TotalQuantity,
                        TotalQuantityPerM2 = productGroup.TotalQuantityPerM2,
                        TotalQuantityPerUnit = productGroup.TotalQuantityPerUnit
                    }
                }
                : productGroup.SizeRows;
        }

        private void AddPdfHeading(Document document, string heading)
        {
            var exportHeading = ReportExportHeading.Parse(heading);
            if (!exportHeading.HasFilterSummary)
            {
                document.Add(new Paragraph(exportHeading.Title)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(13)
                    .SetMarginBottom(12));
                return;
            }

            document.Add(CreatePdfHeadingTable(exportHeading)
                .SetMarginBottom(12));
        }

        private static Table CreatePdfHeadingTable(ReportExportHeading heading, PdfFont? font = null)
        {
            var title = new Paragraph(heading.Title)
                .SimulateBold()
                .SetFontSize(13)
                .SetTextAlignment(TextAlignment.CENTER);
            var leftFilter = new Paragraph(heading.LeftFilterSummary)
                .SetFontSize(9)
                .SetTextAlignment(TextAlignment.LEFT);
            var rightFilter = new Paragraph(heading.RightFilterSummary)
                .SetFontSize(9)
                .SetTextAlignment(TextAlignment.RIGHT);

            if (font != null)
            {
                title.SetFont(font);
                leftFilter.SetFont(font);
                rightFilter.SetFont(font);
            }

            var table = new Table(UnitValue.CreatePercentArray(new[] { 0.25f, 0.5f, 0.25f }))
                .UseAllAvailableWidth();
            table.AddCell(new Cell()
                .SetBorder(iText.Layout.Borders.Border.NO_BORDER)
                .SetPadding(0)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .Add(leftFilter));
            table.AddCell(new Cell()
                .SetBorder(iText.Layout.Borders.Border.NO_BORDER)
                .SetPadding(0)
                .Add(title));
            table.AddCell(new Cell()
                .SetBorder(iText.Layout.Borders.Border.NO_BORDER)
                .SetPadding(0)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .Add(rightFilter));
            return table;
        }

        private static void SetReportWorksheetHeading(IXLWorksheet worksheet, int lastColumn, string heading)
        {
            var exportHeading = ReportExportHeading.Parse(heading);
            var titleRange = worksheet.Range(1, 1, 1, lastColumn).Merge();
            titleRange.Value = exportHeading.Title;
            StyleSheetHeading(titleRange);

            if (exportHeading.HasFilterSummary)
            {
                var filterRange = worksheet.Range(2, 1, 2, lastColumn).Merge();
                filterRange.Value = exportHeading.FilterSummary;
                filterRange.Style.Font.Italic = true;
                filterRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                filterRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            }
        }

        private static readonly DeviceRgb PerM2QuantityPdfColor = new(0, 128, 0);
        private static readonly DeviceRgb PdfSplitSummaryRowColor = new(242, 242, 242);
        private static readonly XLColor PerM2QuantityExcelColor = XLColor.FromHtml("#008000");

        private Table CreatePdfTable(float[] widths, params string[] headers)
        {
            var table = new Table(UnitValue.CreatePercentArray(widths))
                .UseAllAvailableWidth()
                .SetKeepTogether(false);

            foreach (var header in headers)
            {
                table.AddHeaderCell(CreatePdfHeaderCell(header));
            }

            return table;
        }

        private Cell CreatePdfHeaderCell(string text)
        {
            return new Cell()
                .Add(new Paragraph(text))
                .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfBodyCell(string text, int rowSpan = 1, int colSpan = 1, Color? fontColor = null)
        {
            var paragraph = new Paragraph(text);
            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            return new Cell(rowSpan, colSpan)
                .Add(paragraph)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SetPadding(5);
        }

        private Cell CreatePdfBodyCell(Paragraph paragraph, int rowSpan = 1, int colSpan = 1)
        {
            return new Cell(rowSpan, colSpan)
                .Add(paragraph)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SetPadding(5);
        }

        private Cell CreatePdfTotalCell(string text, int colSpan = 1, Color? fontColor = null)
        {
            var paragraph = new Paragraph(text);
            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(new DeviceRgb(255, 243, 176))
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfTotalCell(Paragraph paragraph, int colSpan = 1)
        {
            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(new DeviceRgb(255, 243, 176))
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfSubtotalCell(string text, int colSpan = 1, Color? fontColor = null)
        {
            var paragraph = new Paragraph(text);
            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(new DeviceRgb(216, 236, 255))
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfSubtotalCell(Paragraph paragraph, int colSpan = 1)
        {
            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(new DeviceRgb(216, 236, 255))
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfGrandTotalCell(string text, int colSpan = 1, Color? fontColor = null)
        {
            var paragraph = new Paragraph(text);
            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(new DeviceRgb(215, 239, 198))
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfGrandTotalCell(Paragraph paragraph, int colSpan = 1)
        {
            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(new DeviceRgb(215, 239, 198))
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfSplitSummaryCell(string text, int colSpan = 1, Color? fontColor = null)
        {
            var paragraph = new Paragraph(text);
            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(PdfSplitSummaryRowColor)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private Cell CreatePdfSplitSummaryCell(Paragraph paragraph, int colSpan = 1)
        {
            return new Cell(1, colSpan)
                .Add(paragraph)
                .SetBackgroundColor(PdfSplitSummaryRowColor)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SimulateBold()
                .SetPadding(5);
        }

        private PdfFont GetPdfFont()
        {
            var fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
            if (!System.IO.File.Exists(fontPath))
            {
                throw new FileNotFoundException("Font file not found for PDF generation.", fontPath);
            }

            return CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
        }

        private static void SetSheetHeaders(IXLWorksheet worksheet, int row, params string[] headers)
        {
            SetSheetHeaders(worksheet, row, 1, headers);
        }

        private static void SetSheetHeaders(IXLWorksheet worksheet, int row, int firstColumn, params string[] headers)
        {
            for (var index = 0; index < headers.Length; index++)
            {
                worksheet.Cell(row, firstColumn + index).Value = headers[index];
            }

            var headerRange = worksheet.Range(row, firstColumn, row, firstColumn + headers.Length - 1);
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;
            headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static void StyleSheetHeading(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Font.FontSize = 14;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static void StyleMergedLabelCell(IXLRange range)
        {
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            range.Style.Font.Bold = true;
        }

        private static void StyleTotalRow(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#fff3b0");
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static void StyleSubtotalRow(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#d8ecff");
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static void StyleGrandTotalRow(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#d7efc6");
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static void StyleWorksheetTable(IXLRange range)
        {
            range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static Color? GetPdfQuantityFontColor(int quantityPerM2)
        {
            return quantityPerM2 > 0 ? PerM2QuantityPdfColor : null;
        }

        private static Paragraph CreatePdfQuantityParagraph(string text, int quantityPerM2, int quantityPerUnit, bool bold = false)
        {
            var paragraph = new Paragraph();
            if (bold)
            {
                paragraph.SimulateBold();
            }

            if (quantityPerM2 > 0 && quantityPerUnit > 0)
            {
                paragraph.Add(new Text($"{quantityPerM2 + quantityPerUnit} ("));
                paragraph.Add(new Text(quantityPerM2.ToString()).SetFontColor(PerM2QuantityPdfColor));
                paragraph.Add(new Text($"+{quantityPerUnit})"));
                return paragraph;
            }

            if (quantityPerM2 > 0)
            {
                paragraph.Add(new Text(text).SetFontColor(PerM2QuantityPdfColor));
                return paragraph;
            }

            paragraph.Add(new Text(text));
            return paragraph;
        }

        private Cell CreatePdfQuantityBodyCell(string text, int quantityPerM2, int quantityPerUnit)
        {
            return CreatePdfBodyCell(CreatePdfQuantityParagraph(text, quantityPerM2, quantityPerUnit));
        }

        private Cell CreatePdfQuantityTotalCell(string text, int quantityPerM2, int quantityPerUnit)
        {
            return CreatePdfTotalCell(CreatePdfQuantityParagraph(text, quantityPerM2, quantityPerUnit, bold: true));
        }

        private Cell CreatePdfQuantitySubtotalCell(string text, int quantityPerM2, int quantityPerUnit)
        {
            return CreatePdfSubtotalCell(CreatePdfQuantityParagraph(text, quantityPerM2, quantityPerUnit, bold: true));
        }

        private Cell CreatePdfQuantityGrandTotalCell(string text, int quantityPerM2, int quantityPerUnit)
        {
            return CreatePdfGrandTotalCell(CreatePdfQuantityParagraph(text, quantityPerM2, quantityPerUnit, bold: true));
        }

        private Cell CreatePdfQuantitySplitSummaryCell(string text, int quantityPerM2, int quantityPerUnit)
        {
            return CreatePdfSplitSummaryCell(CreatePdfQuantityParagraph(text, quantityPerM2, quantityPerUnit, bold: true));
        }

        private static void ApplyExcelQuantityColor(IXLCell cell, int quantityPerM2)
        {
            if (quantityPerM2 > 0)
            {
                cell.Style.Font.FontColor = PerM2QuantityExcelColor;
            }
            else
            {
                cell.Style.Font.FontColor = XLColor.Black;
            }
        }

        private static void SetExcelQuantityDisplay(IXLCell cell, int totalQuantity, int totalQuantityPerM2, int totalQuantityPerUnit)
        {
            cell.Style.Font.FontColor = XLColor.Black;

            if (totalQuantityPerM2 > 0 && totalQuantityPerUnit > 0)
            {
                cell.Value = string.Empty;
                cell.Style.NumberFormat.Format = "@";
                var richText = cell.GetRichText();
                richText.ClearText();
                richText.AddText($"{totalQuantity} (");
                richText.AddText(totalQuantityPerM2.ToString()).SetFontColor(PerM2QuantityExcelColor);
                richText.AddText($"+{totalQuantityPerUnit})");
                return;
            }

            cell.Value = totalQuantity;
            cell.Style.NumberFormat.Format = "0";
            ApplyExcelQuantityColor(cell, totalQuantityPerM2);
        }

        private static void SetExcelQuantityHelperValues(
            IXLWorksheet worksheet,
            int row,
            int perM2HelperColumn,
            int perUnitHelperColumn,
            int totalQuantityPerM2,
            int totalQuantityPerUnit)
        {
            worksheet.Cell(row, perM2HelperColumn).Value = totalQuantityPerM2;
            worksheet.Cell(row, perM2HelperColumn).Style.NumberFormat.Format = "0";
            worksheet.Cell(row, perUnitHelperColumn).Value = totalQuantityPerUnit;
            worksheet.Cell(row, perUnitHelperColumn).Style.NumberFormat.Format = "0";
        }

        private static void SetExcelQuantityHelperFormulas(
            IXLWorksheet worksheet,
            int row,
            int perM2HelperColumn,
            int perUnitHelperColumn,
            string perM2Formula,
            string perUnitFormula)
        {
            worksheet.Cell(row, perM2HelperColumn).FormulaA1 = perM2Formula;
            worksheet.Cell(row, perM2HelperColumn).Style.NumberFormat.Format = "0";
            worksheet.Cell(row, perUnitHelperColumn).FormulaA1 = perUnitFormula;
            worksheet.Cell(row, perUnitHelperColumn).Style.NumberFormat.Format = "0";
        }

        private static int AppendExcelSplitOverallRows(
            IXLWorksheet worksheet,
            int startRow,
            int mergedLabelEndColumn,
            int quantityColumn,
            int m2Column,
            int perM2HelperColumn,
            int perUnitHelperColumn,
            IEnumerable<int> sourceRows)
        {
            var normalizedRows = sourceRows
                .Distinct()
                .OrderBy(row => row)
                .ToList();

            worksheet.Range(startRow, 1, startRow, mergedLabelEndColumn).Merge().Value =
                $"{@Inventar.Resources.Resource.TotalQuantity} ({@Inventar.Resources.Resource.PerM2})";
            worksheet.Cell(startRow, quantityColumn).FormulaA1 = BuildRowsSumFormula(perM2HelperColumn, normalizedRows);
            worksheet.Cell(startRow, quantityColumn).Style.NumberFormat.Format = "0";
            StyleSubtotalRow(worksheet.Range(startRow, 1, startRow, m2Column));
            worksheet.Cell(startRow, quantityColumn).Style.Font.FontColor = PerM2QuantityExcelColor;

            var secondRow = startRow + 1;
            worksheet.Range(secondRow, 1, secondRow, mergedLabelEndColumn).Merge().Value =
                $"{@Inventar.Resources.Resource.TotalQuantity} ({@Inventar.Resources.Resource.PerUnit})";
            worksheet.Cell(secondRow, quantityColumn).FormulaA1 = BuildRowsSumFormula(perUnitHelperColumn, normalizedRows);
            worksheet.Cell(secondRow, quantityColumn).Style.NumberFormat.Format = "0";
            StyleSubtotalRow(worksheet.Range(secondRow, 1, secondRow, m2Column));

            var finalRow = secondRow + 1;
            worksheet.Range(finalRow, 1, finalRow, mergedLabelEndColumn).Merge().Value = $"{@Inventar.Resources.Resource.Total}:";
            worksheet.Cell(finalRow, quantityColumn).FormulaA1 = BuildRangeSumFormula(quantityColumn, startRow, secondRow);
            worksheet.Cell(finalRow, quantityColumn).Style.NumberFormat.Format = "0";
            worksheet.Cell(finalRow, m2Column).FormulaA1 = BuildRowsSumFormula(m2Column, normalizedRows);
            worksheet.Cell(finalRow, m2Column).Style.NumberFormat.Format = "0.00";
            StyleGrandTotalRow(worksheet.Range(finalRow, 1, finalRow, m2Column));

            return finalRow;
        }

        private static void FinalizeSimpleWorksheet(IXLWorksheet worksheet, int lastRow, int columnCount)
        {
            var usedRange = worksheet.Range(1, 1, lastRow, columnCount);
            usedRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            usedRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            usedRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            usedRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static string GetExcelColumnLetter(int columnNumber)
        {
            var dividend = columnNumber;
            var columnName = string.Empty;

            while (dividend > 0)
            {
                var modulo = (dividend - 1) % 26;
                columnName = Convert.ToChar('A' + modulo) + columnName;
                dividend = (dividend - modulo) / 26;
            }

            return columnName;
        }

        private static string BuildRangeSumFormula(int columnNumber, int startRow, int endRow)
        {
            if (endRow < startRow)
            {
                return "0";
            }

            var columnLetter = GetExcelColumnLetter(columnNumber);
            return startRow == endRow
                ? $"{columnLetter}{startRow}"
                : $"SUM({columnLetter}{startRow}:{columnLetter}{endRow})";
        }

        private static string BuildRowsSumFormula(int columnNumber, IEnumerable<int> rows)
        {
            var normalizedRows = rows
                .Distinct()
                .OrderBy(row => row)
                .ToList();

            if (normalizedRows.Count == 0)
            {
                return "0";
            }

            var columnLetter = GetExcelColumnLetter(columnNumber);
            return normalizedRows.Count == 1
                ? $"{columnLetter}{normalizedRows[0]}"
                : $"SUM({string.Join(",", normalizedRows.Select(row => $"{columnLetter}{row}"))})";
        }

        private static HashSet<string>? NormalizeSelection(IEnumerable<string>? selectedValues)
        {
            var values = selectedValues?
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return values is { Count: > 0 } ? values : null;
        }

        private static bool IsSelected(string value, HashSet<string>? selectedValues)
        {
            return selectedValues == null || selectedValues.Contains(value.Trim());
        }

        private static decimal CalculateItemM2PerUnit(SaleReportRow item)
        {
            return PoMjeriHelper.CalculateM2PerUnit(item.PerM2, item.Width, item.Length) ?? 0m;
        }

        private static decimal CalculateItemM2Total(SaleReportRow item)
        {
            return PoMjeriHelper.CalculateM2Total(item.PerM2, item.Width, item.Length, item.Quantity) ?? 0m;
        }

        private static string BuildSizeLabel(int? width, int? length)
        {
            return width.HasValue && length.HasValue
                ? $"{width.Value}x{length.Value}"
                : "-";
        }

        private static string BuildColorLabel(string? color)
        {
            return string.IsNullOrWhiteSpace(color) ? "-" : color.Trim();
        }

        private static string BuildProductNameLabel(string? productName)
        {
            return string.IsNullOrWhiteSpace(productName) ? "-" : productName.Trim();
        }

        private static string BuildProductNumberLabel(string? productNumber)
        {
            return string.IsNullOrWhiteSpace(productNumber) ? "-" : productNumber.Trim();
        }

        private static string BuildReportProductNameLabel(SaleReportRow row)
        {
            var productName = BuildProductNameLabel(row.ProductName);
            return $"{productName} ({BuildProductNumberLabel(row.ProductNumber)})";
        }

        private static string BuildHeadingWithPeriod(string heading, DateTime? startDate, DateTime? endDate)
        {
            var periodLabel = BuildActivePeriodLabel(startDate, endDate);
            return string.IsNullOrWhiteSpace(periodLabel)
                ? heading
                : $"{heading} ({periodLabel})";
        }

        private static string BuildActivePeriodLabel(DateTime? startDate, DateTime? endDate)
        {
            if (startDate.HasValue && endDate.HasValue)
            {
                return $"{startDate.Value:dd-MM-yyyy} - {endDate.Value:dd-MM-yyyy}";
            }

            if (startDate.HasValue)
            {
                return $"od {startDate.Value:dd-MM-yyyy}";
            }

            if (endDate.HasValue)
            {
                return $"do {endDate.Value:dd-MM-yyyy}";
            }

            return string.Empty;
        }

        private sealed class SaleReportRow
        {
            public string? ProductNumber { get; set; }
            public string ProductName { get; set; } = string.Empty;
            public int? Width { get; set; }
            public int? Length { get; set; }
            public string? Color { get; set; }
            public int Quantity { get; set; }
            public bool PerM2 { get; set; }
            public bool PoMjeri { get; set; }
            public bool ProductDisabled { get; set; }
        }
    }
}
