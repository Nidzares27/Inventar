using Inventar.Data;
using Inventar.Models;
using Inventar.Services;
using Inventar.Utils;
using Inventar.ViewModels.Login_Register;
using ClosedXML.Excel;
using iText.IO.Font;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Element;
using iText.Layout.Properties;
using static iText.Kernel.Font.PdfFontFactory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using Path = System.IO.Path;

namespace Inventar.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly UserManager<AppUser> _userManager;
        private readonly SignInManager<AppUser> _signInManager;
        private readonly ApplicationDbContext _context;
        private readonly IEmailSender _emailSender;
        private readonly ISessionService _sessionService;
        private readonly ILiveCartDisplayService _liveCartDisplayService;
        private readonly IWebHostEnvironment _environment;

        public HomeController(ILogger<HomeController> logger, UserManager<AppUser> userManager, SignInManager<AppUser> signInManager, ApplicationDbContext context, IEmailSender emailSender, ISessionService sessionService, ILiveCartDisplayService liveCartDisplayService, IWebHostEnvironment environment)
        {
            _logger = logger;
            _userManager = userManager;
            _signInManager = signInManager;
            _context = context;
            _emailSender = emailSender;
            _sessionService = sessionService;
            _liveCartDisplayService = liveCartDisplayService;
            _environment = environment;
        }

        private static bool HasValidUserInventoryVisibility(
            bool canViewKasmirWarehouse,
            bool canViewNagradaWarehouse,
            bool canViewUnitProducts,
            bool canViewM2Products)
        {
            return (canViewKasmirWarehouse || canViewNagradaWarehouse) &&
                   (canViewUnitProducts || canViewM2Products);
        }

        private static string GetUserInventoryVisibilityValidationMessage()
        {
            return Inventar.Resources.Resource.ResourceManager.GetString("UserInventoryVisibilityRequired") ??
                "Select at least one warehouse and at least one product type for a User account.";
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> AllAccounts()
        {
            try
            {
                var users = _userManager.Users.ToList();
                var userList = new List<UserWithRoleViewModel>();

                foreach (var user in users)
                {
                    var roles = await _userManager.GetRolesAsync(user);
                    userList.Add(new UserWithRoleViewModel
                    {
                        FirstName = user.FirstName,
                        LastName = user.LastName,
                        Email = user.Email,
                        Role = roles.FirstOrDefault() ?? "",
                        CanViewProductGallery = user.CanViewProductGallery,
                        CanViewGeneralPrices = user.CanViewGeneralPrices,
                        CanViewSales = user.CanViewSales,
                        CanViewSimilarProductPrice = user.CanViewSimilarProductPrice,
                        CanViewInventoryTotals = user.CanViewInventoryTotals,
                        CanViewKasmirWarehouse = user.CanViewKasmirWarehouse,
                        CanViewNagradaWarehouse = user.CanViewNagradaWarehouse,
                        CanViewUnitProducts = user.CanViewUnitProducts,
                        CanViewM2Products = user.CanViewM2Products
                    });
                }

                return View(userList);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occurred while loading user accounts.");
                return View("Index");
            }
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ClientsList()
        {
            var customerNames = await _context.Prodaje
                .AsNoTracking()
                .Where(sale => !sale.Disabled && !string.IsNullOrWhiteSpace(sale.CustomerFullName))
                .Select(sale => sale.CustomerFullName)
                .ToListAsync();

            var clients = customerNames
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .Select(name => new ClientListItemViewModel { FullName = name })
                .ToList();

            return View(clients);
        }

        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> Customer(
            string? customerFullName,
            string? tab = null,
            DateOnly? startDate = null,
            DateOnly? endDate = null,
            bool? includeKasmir = null,
            bool? includeNagrada = null,
            bool? includeUnit = null,
            bool? includeM2 = null,
            bool? showM2Total = null,
            bool? showQuantity = null,
            bool? showTotalPrice = null,
            bool? showPossibleEarnings = null)
        {
            var normalizedCustomerName = TextEncodingHelper.NormalizeInput(customerFullName);
            if (string.IsNullOrWhiteSpace(normalizedCustomerName))
            {
                TempData["ErrorMessage"] = GetLocalizedText("CustomerNameNotFound", "Customer was not found.");
                return RedirectToAction(nameof(ClientsList));
            }

            var customerNameKey = normalizedCustomerName.ToUpperInvariant();
            var customerName = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == customerNameKey)
                .Select(sale => sale.CustomerFullName.Trim())
                .FirstOrDefaultAsync();

            if (string.IsNullOrWhiteSpace(customerName))
            {
                TempData["ErrorMessage"] = GetLocalizedText("CustomerNameNotFound", "Customer was not found.");
                return RedirectToAction(nameof(ClientsList));
            }

            var isPerProductsTab = string.Equals(tab, "per-products", StringComparison.OrdinalIgnoreCase);
            var isBalanceSheetTab = string.Equals(tab, "balance-sheet", StringComparison.OrdinalIgnoreCase);
            var selectedIncludeKasmir = includeKasmir ?? true;
            var selectedIncludeNagrada = includeNagrada ?? true;
            var selectedIncludeUnit = includeUnit ?? true;
            var selectedIncludeM2 = includeM2 ?? true;
            var selectedShowM2Total = showM2Total ?? false;
            var selectedShowQuantity = showQuantity ?? false;
            var selectedShowTotalPrice = showTotalPrice ?? true;
            var selectedShowPossibleEarnings = showPossibleEarnings ?? false;
            var validationMessage = startDate.HasValue && endDate.HasValue && startDate > endDate
                ? GetLocalizedText(
                    "PotentialEarningsInvalidDateRange",
                    "The end date must be on or after the start date.")
                : null;

            if (isBalanceSheetTab)
            {
                return View(new CustomerViewModel
                {
                    FullName = customerName,
                    ActiveTab = "balance-sheet",
                    StartDate = startDate,
                    EndDate = endDate,
                    ValidationMessage = validationMessage
                });
            }

            if (!isPerProductsTab)
            {
                var dailySales = validationMessage == null
                    ? await BuildCustomerDailyParametersAsync(
                        customerNameKey,
                        startDate,
                        endDate,
                        new WarehouseReportFilter(selectedIncludeKasmir, selectedIncludeNagrada))
                    : Array.Empty<CustomerDailyParameterViewModel>();

                return View(new CustomerViewModel
                {
                    FullName = customerName,
                    DailySales = dailySales,
                    StartDate = startDate,
                    EndDate = endDate,
                    IncludeKasmir = selectedIncludeKasmir,
                    IncludeNagrada = selectedIncludeNagrada,
                    ShowM2Total = selectedShowM2Total,
                    ShowQuantity = selectedShowQuantity,
                    ShowTotalPrice = selectedShowTotalPrice,
                    ShowPossibleEarnings = selectedShowPossibleEarnings,
                    ValidationMessage = validationMessage
                });
            }

            var salesQuery = BuildCustomerSalesQuery(customerNameKey);

            if (validationMessage == null)
            {
                if (startDate.HasValue)
                {
                    var start = startDate.Value.ToDateTime(TimeOnly.MinValue);
                    salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje >= start);
                }

                if (endDate.HasValue)
                {
                    var exclusiveEnd = endDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
                    salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje < exclusiveEnd);
                }

                if (!selectedIncludeKasmir && !selectedIncludeNagrada)
                {
                    salesQuery = salesQuery.Where(_ => false);
                }
                else if (!(selectedIncludeKasmir && selectedIncludeNagrada))
                {
                    var selectedWarehouse = selectedIncludeKasmir
                        ? Tepih.KasmirWarehouseValue
                        : Tepih.NagradaWarehouseValue;
                    salesQuery = salesQuery.Where(sale => sale.Tepih.Warehouse == selectedWarehouse);
                }

                if (!selectedIncludeUnit && !selectedIncludeM2)
                {
                    salesQuery = salesQuery.Where(_ => false);
                }
                else if (!(selectedIncludeUnit && selectedIncludeM2))
                {
                    if (selectedIncludeM2)
                    {
                        salesQuery = salesQuery.Where(sale => sale.Tepih.PerM2 || sale.Tepih.PoMjeri);
                    }
                    else
                    {
                        salesQuery = salesQuery.Where(sale => !sale.Tepih.PerM2 && !sale.Tepih.PoMjeri);
                    }
                }
            }

            var groupedSales = validationMessage == null
                ? await salesQuery.ToListAsync()
                : new List<Prodaja>();
            var productGroups = groupedSales
                .Where(sale => sale.Tepih != null)
                .GroupBy(sale => new
                {
                    ProductNumber = sale.Tepih.ProductNumber ?? string.Empty,
                    ProductName = sale.Tepih.Name ?? string.Empty
                })
                .Select(group => new CustomerProductGroupViewModel
                {
                    ProductNumber = TextEncodingHelper.Decode(group.Key.ProductNumber)?.Trim() ?? string.Empty,
                    ProductName = TextEncodingHelper.Decode(group.Key.ProductName)?.Trim() ?? string.Empty,
                    TotalQuantityPerM2 = group
                        .Where(sale => QuantitySplitHelper.IsM2Like(sale.Tepih.PerM2, sale.Tepih.PoMjeri))
                        .Sum(sale => sale.Quantity),
                    TotalQuantityPerUnit = group
                        .Where(sale => !QuantitySplitHelper.IsM2Like(sale.Tepih.PerM2, sale.Tepih.PoMjeri))
                        .Sum(sale => sale.Quantity),
                    TotalM2 = DecimalPrecision.Round(group
                        .Where(sale => QuantitySplitHelper.IsM2Like(sale.Tepih.PerM2, sale.Tepih.PoMjeri))
                        .Sum(sale => PoMjeriHelper.CalculateM2Total(
                            true,
                            PoMjeriHelper.GetEffectiveWidth(sale.Tepih, sale),
                            PoMjeriHelper.GetEffectiveLength(sale.Tepih, sale),
                            sale.Quantity) ?? 0m)),
                    HasM2Products = group.Any(sale => QuantitySplitHelper.IsM2Like(sale.Tepih.PerM2, sale.Tepih.PoMjeri)),
                    HasUnitProducts = group.Any(sale => !QuantitySplitHelper.IsM2Like(sale.Tepih.PerM2, sale.Tepih.PoMjeri))
                })
                .OrderBy(group => group.HasM2Products ? 0 : 1)
                .ThenByDescending(group => group.HasM2Products ? group.TotalM2 : group.TotalQuantityPerUnit)
                .ThenBy(group => group.ProductName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(group => group.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            return View(new CustomerViewModel
            {
                FullName = customerName,
                ActiveTab = "per-products",
                ProductGroups = productGroups,
                StartDate = startDate,
                EndDate = endDate,
                IncludeKasmir = selectedIncludeKasmir,
                IncludeNagrada = selectedIncludeNagrada,
                IncludeUnit = selectedIncludeUnit,
                IncludeM2 = selectedIncludeM2,
                ValidationMessage = validationMessage
            });
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> CustomerBalanceSheetPurchaseDates(
            string? customerFullName,
            int year,
            int month)
        {
            if (year is < 2000 or > 2100 || month is < 1 or > 12)
            {
                return BadRequest();
            }

            var normalizedCustomerName = TextEncodingHelper.NormalizeInput(customerFullName);
            if (string.IsNullOrWhiteSpace(normalizedCustomerName))
            {
                return BadRequest();
            }

            var customerNameKey = normalizedCustomerName.ToUpperInvariant();
            var monthStart = new DateTime(year, month, 1);
            var nextMonthStart = monthStart.AddMonths(1);

            var purchaseDates = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == customerNameKey &&
                    sale.VrijemeProdaje >= monthStart &&
                    sale.VrijemeProdaje < nextMonthStart)
                .Select(sale => sale.VrijemeProdaje.Date)
                .ToListAsync();

            var refundDates = await _context.CustomerProductRefunds
                .AsNoTracking()
                .Where(refund =>
                    refund.CustomerFullName.Trim().ToUpper() == customerNameKey &&
                    refund.ReturnedAt >= monthStart &&
                    refund.ReturnedAt < nextMonthStart)
                .Select(refund => refund.ReturnedAt.Date)
                .ToListAsync();

            return Json(purchaseDates.Concat(refundDates).Distinct().Select(purchaseDate =>
                purchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ExportCustomerParametersPdf(
            string? customerFullName,
            DateOnly? startDate,
            DateOnly? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? showM2Total,
            bool? showQuantity,
            bool? showTotalPrice,
            bool? showPossibleEarnings)
        {
            var exportData = await GetCustomerParameterExportDataAsync(
                customerFullName,
                startDate,
                endDate,
                includeKasmir,
                includeNagrada,
                showM2Total,
                showQuantity,
                showTotalPrice,
                showPossibleEarnings);

            if (exportData == null)
            {
                return BadRequest(GetLocalizedText("CustomerNameNotFound", "Customer was not found."));
            }

            if (startDate.HasValue && endDate.HasValue && startDate > endDate)
            {
                return BadRequest(GetLocalizedText(
                    "PotentialEarningsInvalidDateRange",
                    "The end date must be on or after the start date."));
            }

            try
            {
                using var stream = new MemoryStream();
                using var writer = new PdfWriter(stream);
                using var pdf = new PdfDocument(writer);
                using var document = new Document(pdf, PageSize.A5);
                document.SetMargins(20, 16, 20, 16);

                var fontPath = Path.Combine(_environment.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Customer parameter PDF font was not found at {FontPath}.", fontPath);
                    return StatusCode(StatusCodes.Status500InternalServerError, "Font file is missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font).SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                document.Add(new Paragraph($"{GetLocalizedText("CustomerParameters", "Parameters")}: {exportData.CustomerName}")
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(13)
                    .SetMarginBottom(2));

                var dateRangeText = BuildCustomerParametersDateRangeText(startDate, endDate);
                var warehouseText = WarehouseReportFilter
                    .FromInputs(includeKasmir, includeNagrada)
                    .ToDisplayLabel(Inventar.Resources.Resource.Warehouse);
                var exportFilterText = string.Join(
                    " | ",
                    new[] { dateRangeText, warehouseText }.Where(text => !string.IsNullOrWhiteSpace(text)));
                if (!string.IsNullOrWhiteSpace(exportFilterText))
                {
                    document.Add(new Paragraph(exportFilterText)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SetFontSize(9)
                        .SetMarginBottom(10));
                }

                var table = new Table(UnitValue.CreatePercentArray(exportData.Columns.Count))
                    .UseAllAvailableWidth();
                foreach (var column in exportData.Columns)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(column.Header).SimulateBold())
                        .SetBackgroundColor(new DeviceRgb(220, 236, 244))
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SetVerticalAlignment(VerticalAlignment.MIDDLE));
                }

                foreach (var dailySale in exportData.DailySales)
                {
                    foreach (var column in exportData.Columns)
                    {
                        table.AddCell(new Cell()
                            .Add(new Paragraph(GetCustomerParameterValue(dailySale, column.Key)))
                            .SetTextAlignment(TextAlignment.CENTER)
                            .SetVerticalAlignment(VerticalAlignment.MIDDLE));
                    }
                }

                foreach (var column in exportData.Columns)
                {
                    table.AddCell(new Cell()
                        .Add(new Paragraph(GetCustomerParameterTotalValue(exportData.DailySales, column.Key)).SimulateBold())
                        .SetBackgroundColor(new DeviceRgb(217, 234, 211))
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SetVerticalAlignment(VerticalAlignment.MIDDLE));
                }

                document.Add(table);
                document.Close();

                return File(
                    stream.ToArray(),
                    "application/pdf",
                    BuildCustomerParametersFileName(exportData.CustomerName, "pdf"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not export customer parameters PDF for {CustomerName}.", customerFullName);
                return StatusCode(StatusCodes.Status500InternalServerError, "An error occurred while generating the PDF.");
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ExportCustomerParametersExcel(
            string? customerFullName,
            DateOnly? startDate,
            DateOnly? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? showM2Total,
            bool? showQuantity,
            bool? showTotalPrice,
            bool? showPossibleEarnings)
        {
            var exportData = await GetCustomerParameterExportDataAsync(
                customerFullName,
                startDate,
                endDate,
                includeKasmir,
                includeNagrada,
                showM2Total,
                showQuantity,
                showTotalPrice,
                showPossibleEarnings);

            if (exportData == null)
            {
                return BadRequest(GetLocalizedText("CustomerNameNotFound", "Customer was not found."));
            }

            if (startDate.HasValue && endDate.HasValue && startDate > endDate)
            {
                return BadRequest(GetLocalizedText(
                    "PotentialEarningsInvalidDateRange",
                    "The end date must be on or after the start date."));
            }

            try
            {
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(GetLocalizedText("CustomerParameters", "Parameters"));
                var lastColumn = exportData.Columns.Count;
                var headingRange = worksheet.Range(1, 1, 1, lastColumn);
                headingRange.Merge();
                headingRange.Value = $"{GetLocalizedText("CustomerParameters", "Parameters")}: {exportData.CustomerName}";
                headingRange.Style.Font.Bold = true;
                headingRange.Style.Font.FontSize = 14;
                headingRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                headingRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#E9F4F2");

                var dateRangeText = BuildCustomerParametersDateRangeText(startDate, endDate);
                var warehouseText = WarehouseReportFilter
                    .FromInputs(includeKasmir, includeNagrada)
                    .ToDisplayLabel(Inventar.Resources.Resource.Warehouse);
                var exportFilterText = string.Join(
                    " | ",
                    new[] { dateRangeText, warehouseText }.Where(text => !string.IsNullOrWhiteSpace(text)));
                if (!string.IsNullOrWhiteSpace(exportFilterText))
                {
                    var dateRangeCell = worksheet.Range(2, 1, 2, lastColumn);
                    dateRangeCell.Merge();
                    dateRangeCell.Value = exportFilterText;
                    dateRangeCell.Style.Font.Italic = true;
                    dateRangeCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                }

                const int headerRow = 4;
                for (var columnIndex = 0; columnIndex < exportData.Columns.Count; columnIndex++)
                {
                    worksheet.Cell(headerRow, columnIndex + 1).Value = exportData.Columns[columnIndex].Header;
                }

                var headerRange = worksheet.Range(headerRow, 1, headerRow, lastColumn);
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCECF4");
                headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

                var currentRow = headerRow + 1;
                foreach (var dailySale in exportData.DailySales)
                {
                    for (var columnIndex = 0; columnIndex < exportData.Columns.Count; columnIndex++)
                    {
                        var column = exportData.Columns[columnIndex];
                        var cell = worksheet.Cell(currentRow, columnIndex + 1);
                        SetCustomerParameterExcelCellValue(cell, dailySale, column.Key);
                    }

                    currentRow++;
                }

                var totalRow = currentRow;
                for (var columnIndex = 0; columnIndex < exportData.Columns.Count; columnIndex++)
                {
                    var column = exportData.Columns[columnIndex];
                    var cell = worksheet.Cell(totalRow, columnIndex + 1);
                    SetCustomerParameterExcelTotalCellValue(cell, exportData.DailySales, column.Key);
                }

                var dataAndTotalRange = worksheet.Range(headerRow + 1, 1, totalRow, lastColumn);
                dataAndTotalRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                dataAndTotalRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                dataAndTotalRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                dataAndTotalRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                worksheet.Range(totalRow, 1, totalRow, lastColumn).Style.Font.Bold = true;
                worksheet.Range(totalRow, 1, totalRow, lastColumn).Style.Fill.BackgroundColor = XLColor.FromHtml("#D9EAD3");

                worksheet.SheetView.FreezeRows(headerRow);
                worksheet.PageSetup.PageOrientation = XLPageOrientation.Portrait;
                worksheet.PageSetup.PaperSize = XLPaperSize.A5Paper;
                worksheet.PageSetup.CenterHorizontally = true;
                worksheet.PageSetup.SetRowsToRepeatAtTop(headerRow, headerRow);
                worksheet.PageSetup.FitToPages(1, 0);
                ExcelColumnSizing.FitVisibleColumns(workbook);

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    BuildCustomerParametersFileName(exportData.CustomerName, "xlsx"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not export customer parameters Excel file for {CustomerName}.", customerFullName);
                return StatusCode(StatusCodes.Status500InternalServerError, "An error occurred while generating the Excel file.");
            }
        }

        [HttpGet]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ExportCustomerBalanceSheetExcel(
            string? customerFullName,
            DateOnly? startDate,
            DateOnly? endDate)
        {
            if (!startDate.HasValue || !endDate.HasValue)
            {
                return BadRequest(GetLocalizedText(
                    "BalanceSheetDateRangeRequired",
                    "Select both a start date and an end date."));
            }

            if (startDate > endDate)
            {
                return BadRequest(GetLocalizedText(
                    "PotentialEarningsInvalidDateRange",
                    "The end date must be on or after the start date."));
            }

            var exportData = await GetCustomerBalanceSheetExportDataAsync(
                customerFullName,
                startDate.Value,
                endDate.Value);
            if (exportData == null)
            {
                return BadRequest(GetLocalizedText("CustomerNameNotFound", "Customer was not found."));
            }

            try
            {
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(GetLocalizedText("BalanceSheet", "Balance Sheet"));
                PopulateCustomerBalanceSheetWorksheet(worksheet, exportData, startDate.Value, endDate.Value);

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    BuildCustomerBalanceSheetFileName(exportData.CustomerName, startDate.Value, endDate.Value));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not export customer balance sheet Excel file for {CustomerName}.", customerFullName);
                return StatusCode(StatusCodes.Status500InternalServerError, "An error occurred while generating the Excel file.");
            }
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        public async Task<IActionResult> ExportClientBalanceSheetsExcel(
            [FromForm] List<string>? customerFullNames,
            DateOnly? startDate,
            DateOnly? endDate)
        {
            if (!startDate.HasValue || !endDate.HasValue)
            {
                return BadRequest(GetLocalizedText(
                    "BalanceSheetDateRangeRequired",
                    "Select both a start date and an end date."));
            }

            if (startDate > endDate)
            {
                return BadRequest(GetLocalizedText(
                    "PotentialEarningsInvalidDateRange",
                    "The end date must be on or after the start date."));
            }

            var exportData = await GetClientBalanceSheetExportDataAsync(
                customerFullNames,
                startDate.Value,
                endDate.Value);
            if (exportData.Count == 0)
            {
                return BadRequest(GetLocalizedText("CustomerNameNotFound", "Customer was not found."));
            }

            try
            {
                using var workbook = new XLWorkbook();
                var usedWorksheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var customerBalanceSheet in exportData)
                {
                    var worksheet = workbook.Worksheets.Add(
                        GetUniqueBalanceSheetWorksheetName(customerBalanceSheet.CustomerName, usedWorksheetNames));
                    PopulateCustomerBalanceSheetWorksheet(
                        worksheet,
                        customerBalanceSheet,
                        startDate.Value,
                        endDate.Value);
                }

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    BuildClientBalanceSheetsFileName(startDate.Value, endDate.Value));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not export customer balance sheet workbook.");
                return StatusCode(StatusCodes.Status500InternalServerError, "An error occurred while generating the Excel file.");
            }
        }

        private IQueryable<Prodaja> BuildCustomerSalesQuery(string customerNameKey) =>
            _context.Prodaje
                .AsNoTracking()
                .Include(sale => sale.Tepih)
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == customerNameKey);

        private async Task<CustomerBalanceSheetExportData?> GetCustomerBalanceSheetExportDataAsync(
            string? customerFullName,
            DateOnly startDate,
            DateOnly endDate)
        {
            var normalizedCustomerName = TextEncodingHelper.NormalizeInput(customerFullName);
            if (string.IsNullOrWhiteSpace(normalizedCustomerName))
            {
                return null;
            }

            var customerNameKey = normalizedCustomerName.ToUpperInvariant();
            var customerName = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == customerNameKey)
                .Select(sale => sale.CustomerFullName.Trim())
                .FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(customerName))
            {
                return null;
            }

            var sales = await BuildCustomerSalesQuery(customerNameKey)
                .Where(sale =>
                    sale.VrijemeProdaje >= startDate.ToDateTime(TimeOnly.MinValue) &&
                    sale.VrijemeProdaje < endDate.AddDays(1).ToDateTime(TimeOnly.MinValue))
                .ToListAsync();
            var refunds = await _context.CustomerProductRefunds
                .AsNoTracking()
                .Where(refund =>
                    refund.CustomerFullName.Trim().ToUpper() == customerNameKey &&
                    refund.ReturnedAt >= startDate.ToDateTime(TimeOnly.MinValue) &&
                    refund.ReturnedAt < endDate.AddDays(1).ToDateTime(TimeOnly.MinValue))
                .ToListAsync();

            return new CustomerBalanceSheetExportData(
                customerName,
                BuildCustomerBalanceSheetPurchases(sales, refunds));
        }

        private async Task<IReadOnlyList<CustomerBalanceSheetExportData>> GetClientBalanceSheetExportDataAsync(
            IEnumerable<string>? customerFullNames,
            DateOnly startDate,
            DateOnly endDate)
        {
            var requestedCustomers = (customerFullNames ?? Enumerable.Empty<string>())
                .Select(customerName => TextEncodingHelper.NormalizeInput(customerName))
                .Where(customerName => !string.IsNullOrWhiteSpace(customerName))
                .Select(customerName => new CustomerSelection(
                    customerName!,
                    customerName!.ToUpperInvariant()))
                .GroupBy(customer => customer.Key, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToList();
            if (requestedCustomers.Count == 0)
            {
                return Array.Empty<CustomerBalanceSheetExportData>();
            }

            var requestedCustomerKeys = requestedCustomers
                .Select(customer => customer.Key)
                .ToHashSet(StringComparer.Ordinal);
            var existingCustomerNames = await _context.Prodaje
                .AsNoTracking()
                .Where(sale => !sale.Disabled && sale.CustomerFullName != null)
                .Select(sale => sale.CustomerFullName.Trim())
                .ToListAsync();
            var customerNamesByKey = existingCustomerNames
                .Where(customerName => requestedCustomerKeys.Contains(customerName.ToUpperInvariant()))
                .GroupBy(customerName => customerName.ToUpperInvariant(), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            var selectedCustomers = requestedCustomers
                .Where(customer => customerNamesByKey.ContainsKey(customer.Key))
                .Select(customer => new CustomerSelection(
                    customerNamesByKey[customer.Key],
                    customer.Key))
                .ToList();
            if (selectedCustomers.Count == 0)
            {
                return Array.Empty<CustomerBalanceSheetExportData>();
            }

            var selectedCustomerNames = selectedCustomers
                .Select(customer => customer.Name)
                .ToList();
            var start = startDate.ToDateTime(TimeOnly.MinValue);
            var exclusiveEnd = endDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var sales = await _context.Prodaje
                .AsNoTracking()
                .Include(sale => sale.Tepih)
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    selectedCustomerNames.Contains(sale.CustomerFullName.Trim()) &&
                    sale.VrijemeProdaje >= start &&
                    sale.VrijemeProdaje < exclusiveEnd)
                .ToListAsync();
            var salesByCustomerKey = sales
                .GroupBy(sale => sale.CustomerFullName!.Trim().ToUpperInvariant(), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.AsEnumerable(), StringComparer.Ordinal);
            var refunds = await _context.CustomerProductRefunds
                .AsNoTracking()
                .Where(refund =>
                    selectedCustomerNames.Contains(refund.CustomerFullName.Trim()) &&
                    refund.ReturnedAt >= start &&
                    refund.ReturnedAt < exclusiveEnd)
                .ToListAsync();
            var refundsByCustomerKey = refunds
                .GroupBy(refund => refund.CustomerFullName.Trim().ToUpperInvariant(), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.AsEnumerable(), StringComparer.Ordinal);

            return selectedCustomers
                .Select(customer => new CustomerBalanceSheetExportData(
                    customer.Name,
                    BuildCustomerBalanceSheetPurchases(
                        salesByCustomerKey.TryGetValue(customer.Key, out var customerSales)
                            ? customerSales
                            : Enumerable.Empty<Prodaja>(),
                        refundsByCustomerKey.TryGetValue(customer.Key, out var customerRefunds)
                            ? customerRefunds
                            : Enumerable.Empty<CustomerProductRefund>())))
                .ToList();
        }

        private IReadOnlyList<CustomerBalanceSheetPurchase> BuildCustomerBalanceSheetPurchases(
            IEnumerable<Prodaja> sales,
            IEnumerable<CustomerProductRefund>? refunds = null)
        {
            var noWarehouseText = GetLocalizedText("NoWarehouse", "No warehouse");
            var salePurchases = sales
                .Where(sale => sale.Tepih != null)
                .Select(group => new CustomerBalanceSheetPurchase(
                    group.VrijemeProdaje.Date,
                    string.IsNullOrWhiteSpace(group.Tepih.Warehouse) ? noWarehouseText : group.Tepih.Warehouse.Trim(),
                    DecimalPrecision.Round(GetCustomerSaleTotalPrice(group))));
            var refundPurchases = (refunds ?? Enumerable.Empty<CustomerProductRefund>())
                .Select(refund => new CustomerBalanceSheetPurchase(
                    refund.ReturnedAt.Date,
                    string.IsNullOrWhiteSpace(refund.Warehouse) ? noWarehouseText : refund.Warehouse.Trim(),
                    -DecimalPrecision.Round(refund.RefundAmount)));

            var groupedSales = salePurchases
                .GroupBy(purchase => new { purchase.SaleDate, purchase.Warehouse })
                .Select(group => new CustomerBalanceSheetPurchase(
                    group.Key.SaleDate,
                    group.Key.Warehouse,
                    DecimalPrecision.Round(group.Sum(purchase => purchase.TotalPrice))));
            var groupedRefunds = refundPurchases
                .GroupBy(purchase => new { purchase.SaleDate, purchase.Warehouse })
                .Select(group => new CustomerBalanceSheetPurchase(
                    group.Key.SaleDate,
                    group.Key.Warehouse,
                    DecimalPrecision.Round(group.Sum(purchase => purchase.TotalPrice))));

            // Keep refund rows separate from purchases so the yellow section visibly shows
            // the negative adjustment, even when it shares a day and warehouse with a sale.
            return groupedSales
                .Concat(groupedRefunds)
                .OrderBy(purchase => purchase.SaleDate)
                .ThenBy(purchase => purchase.Warehouse, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(purchase => purchase.TotalPrice)
                .ToList();
        }

        private static decimal GetCustomerSaleTotalPrice(Prodaja sale)
        {
            return sale.DirectSaleOriginalTotal ?? InventoryPricingHelper.CalculateDiscountedLineTotal(
                sale.Tepih.PerM2,
                sale.Tepih.PoMjeri,
                sale.Price,
                PoMjeriHelper.GetEffectiveWidth(sale.Tepih, sale),
                PoMjeriHelper.GetEffectiveLength(sale.Tepih, sale),
                sale.Quantity,
                sale.Rabat);
        }

        private void PopulateCustomerBalanceSheetWorksheet(
            IXLWorksheet worksheet,
            CustomerBalanceSheetExportData exportData,
            DateOnly startDate,
            DateOnly endDate)
        {
            const int firstPurchaseRow = 6;
            const int paymentRowCount = 3;
            const string currencyFormat = "#,##0.00 \"€\";- #,##0.00 \"€\"";
            const string negativeCurrencyFormat = "- #,##0.00 \"€\"";

            var customerNameRange = worksheet.Range(1, 1, 1, 2);
            customerNameRange.Merge();
            customerNameRange.Value = exportData.CustomerName;
            customerNameRange.Style.Font.Bold = true;
            customerNameRange.Style.Font.FontSize = 16;
            customerNameRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#E9F4F2");
            customerNameRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            customerNameRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            worksheet.Row(1).Height = 21;

            SetBalanceSheetDateRow(
                worksheet,
                2,
                GetLocalizedText("StartDate", "Start Date"),
                startDate);
            SetBalanceSheetDateRow(
                worksheet,
                3,
                GetLocalizedText("EndDate", "End Date"),
                endDate);

            SetBalanceSheetLabelAndValueRow(
                worksheet,
                4,
                GetLocalizedText("OpeningBalance", "Opening balance"),
                "#FFE699",
                currencyFormat);
            SetBalanceSheetHeaderRow(
                worksheet,
                5,
                Inventar.Resources.Resource.SaleTime,
                Inventar.Resources.Resource.TotalPrice);

            var currentRow = firstPurchaseRow;
            foreach (var purchase in exportData.Purchases)
            {
                worksheet.Cell(currentRow, 1).Value = $"{purchase.SaleDate:dd-MM-yyyy} {purchase.Warehouse}";
                worksheet.Cell(currentRow, 2).Value = purchase.TotalPrice;
                worksheet.Range(currentRow, 1, currentRow, 2).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFFF00");
                worksheet.Range(currentRow, 1, currentRow, 2).Style.Font.Bold = true;
                worksheet.Cell(currentRow, 2).Style.NumberFormat.Format = currencyFormat;
                currentRow++;
            }

            var purchaseTotalRow = currentRow;
            SetBalanceSheetLabelAndValueRow(
                worksheet,
                purchaseTotalRow,
                GetLocalizedText("TotalPurchased", "Total purchased"),
                "#FFC000",
                currencyFormat);
            worksheet.Cell(purchaseTotalRow, 2).FormulaA1 = exportData.Purchases.Count == 0
                ? "=0"
                : $"=SUM(B{firstPurchaseRow}:B{purchaseTotalRow - 1})";

            var paymentHeaderRow = purchaseTotalRow + 1;
            SetBalanceSheetHeaderRow(
                worksheet,
                paymentHeaderRow,
                Inventar.Resources.Resource.PaymentTime,
                Inventar.Resources.Resource.Amount);

            var firstPaymentRow = paymentHeaderRow + 1;
            var lastPaymentRow = firstPaymentRow + paymentRowCount - 1;
            for (var row = firstPaymentRow; row <= lastPaymentRow; row++)
            {
                var rowRange = worksheet.Range(row, 1, row, 2);
                rowRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#92D050");
                rowRange.Style.Font.Bold = true;
                worksheet.Cell(row, 1).Style.DateFormat.Format = "dd-MM-yyyy";
                worksheet.Cell(row, 2).Style.NumberFormat.Format = negativeCurrencyFormat;
            }

            var paymentAmountValidation = worksheet.Range(firstPaymentRow, 2, lastPaymentRow, 2).CreateDataValidation();
            paymentAmountValidation.Decimal.EqualOrGreaterThan(0d);
            paymentAmountValidation.IgnoreBlanks = true;
            paymentAmountValidation.ErrorTitle = GetLocalizedText("InvalidPaymentAmount", "Invalid payment amount");
            paymentAmountValidation.ErrorMessage = GetLocalizedText(
                "PaymentAmountMustNotBeNegative",
                "Payment amount must be zero or greater.");
            paymentAmountValidation.ShowErrorMessage = true;

            var totalPaidRow = lastPaymentRow + 1;
            SetBalanceSheetLabelAndValueRow(
                worksheet,
                totalPaidRow,
                GetLocalizedText("TotalPaid", "Total paid"),
                "#00B050",
                negativeCurrencyFormat);
            worksheet.Cell(totalPaidRow, 2).FormulaA1 = $"=SUM(B{firstPaymentRow}:B{lastPaymentRow})";

            var balanceRow = totalPaidRow + 1;
            SetBalanceSheetLabelAndValueRow(
                worksheet,
                balanceRow,
                GetLocalizedText("BalanceSheet", "Balance Sheet"),
                "#00B0F0",
                currencyFormat);
            worksheet.Cell(balanceRow, 2).FormulaA1 = $"=B4+B{purchaseTotalRow}-B{totalPaidRow}";
            worksheet.Range(balanceRow, 1, balanceRow, 2).Style.Font.FontSize = 14;

            var usedRange = worksheet.Range(4, 1, balanceRow, 2);
            usedRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            usedRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            usedRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            usedRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            worksheet.Column(1).Width = 29;
            worksheet.Column(2).Width = 24;
            worksheet.PageSetup.PageOrientation = XLPageOrientation.Portrait;
            worksheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
            worksheet.PageSetup.CenterHorizontally = true;
            worksheet.PageSetup.FitToPages(1, 0);
        }

        private static string GetUniqueBalanceSheetWorksheetName(
            string customerName,
            ISet<string> usedWorksheetNames)
        {
            var invalidWorksheetCharacters = new[] { '[', ']', ':', '*', '?', '/', '\\' };
            var baseName = string.Concat(customerName
                .Where(character => !char.IsControl(character) && !invalidWorksheetCharacters.Contains(character)))
                .Trim();
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "Customer";
            }

            baseName = baseName[..Math.Min(baseName.Length, 31)];
            var worksheetName = baseName;
            var suffix = 2;
            while (!usedWorksheetNames.Add(worksheetName))
            {
                var suffixText = $" ({suffix++})";
                worksheetName = baseName[..Math.Min(baseName.Length, 31 - suffixText.Length)] + suffixText;
            }

            return worksheetName;
        }

        private static void SetBalanceSheetDateRow(IXLWorksheet worksheet, int row, string label, DateOnly date)
        {
            var range = worksheet.Range(row, 1, row, 2);
            range.Merge();
            range.Value = $"{label}: {date:dd-MM-yyyy}";
            range.Style.Font.FontSize = 10;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }

        private static void SetBalanceSheetHeaderRow(IXLWorksheet worksheet, int row, string firstHeader, string secondHeader)
        {
            worksheet.Cell(row, 1).Value = firstHeader;
            worksheet.Cell(row, 2).Value = secondHeader;
            var range = worksheet.Range(row, 1, row, 2);
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCECF4");
            range.Style.Font.Bold = true;
            range.Style.Font.FontSize = 14;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            worksheet.Row(row).Height = 21;
        }

        private static void SetBalanceSheetLabelAndValueRow(
            IXLWorksheet worksheet,
            int row,
            string label,
            string fillColor,
            string numberFormat)
        {
            worksheet.Cell(row, 1).Value = label;
            worksheet.Cell(row, 2).Style.NumberFormat.Format = numberFormat;
            var range = worksheet.Range(row, 1, row, 2);
            range.Style.Fill.BackgroundColor = XLColor.FromHtml(fillColor);
            range.Style.Font.Bold = true;
            range.Style.Font.FontSize = 14;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            worksheet.Row(row).Height = 21;
        }

        private async Task<IReadOnlyList<CustomerDailyParameterViewModel>> BuildCustomerDailyParametersAsync(
            string customerNameKey,
            DateOnly? startDate,
            DateOnly? endDate,
            WarehouseReportFilter warehouseFilter)
        {
            var salesQuery = BuildCustomerSalesQuery(customerNameKey);
            var refundsQuery = _context.CustomerProductRefunds
                .AsNoTracking()
                .Where(refund => refund.CustomerFullName.Trim().ToUpper() == customerNameKey);
            if (startDate.HasValue)
            {
                var start = startDate.Value.ToDateTime(TimeOnly.MinValue);
                salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje >= start);
                refundsQuery = refundsQuery.Where(refund => refund.ReturnedAt >= start);
            }

            if (endDate.HasValue)
            {
                var exclusiveEnd = endDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue);
                salesQuery = salesQuery.Where(sale => sale.VrijemeProdaje < exclusiveEnd);
                refundsQuery = refundsQuery.Where(refund => refund.ReturnedAt < exclusiveEnd);
            }

            if (!warehouseFilter.IncludeKasmir && !warehouseFilter.IncludeNagrada)
            {
                salesQuery = salesQuery.Where(sale => sale.Tepih.Warehouse == null || sale.Tepih.Warehouse == string.Empty);
                refundsQuery = refundsQuery.Where(refund => refund.Warehouse == null || refund.Warehouse == string.Empty);
            }
            else if (!(warehouseFilter.IncludeKasmir && warehouseFilter.IncludeNagrada))
            {
                var selectedWarehouse = warehouseFilter.IncludeKasmir
                    ? Tepih.KasmirWarehouseValue
                    : Tepih.NagradaWarehouseValue;
                salesQuery = salesQuery.Where(sale => sale.Tepih.Warehouse == selectedWarehouse);
                refundsQuery = refundsQuery.Where(refund => refund.Warehouse == selectedWarehouse);
            }

            var sales = await salesQuery.ToListAsync();
            var refunds = await refundsQuery.ToListAsync();
            var salesByDate = sales
                .Where(sale => sale.Tepih != null)
                .GroupBy(sale => sale.VrijemeProdaje.Date)
                .Select(group => new CustomerDailyParameterViewModel
                {
                    SaleDate = group.Key,
                    M2Total = DecimalPrecision.Round(group.Sum(sale =>
                        PoMjeriHelper.CalculateM2Total(
                            sale.Tepih.PerM2,
                            PoMjeriHelper.GetEffectiveWidth(sale.Tepih, sale),
                            PoMjeriHelper.GetEffectiveLength(sale.Tepih, sale),
                            sale.Quantity) ?? 0m)),
                    Quantity = group
                        .Where(sale => !QuantitySplitHelper.IsM2Like(sale.Tepih.PerM2, sale.Tepih.PoMjeri))
                        .Sum(sale => sale.Quantity),
                    TotalPrice = DecimalPrecision.Round(group.Sum(sale =>
                        sale.DirectSaleOriginalTotal ?? InventoryPricingHelper.CalculateDiscountedLineTotal(
                            sale.Tepih.PerM2,
                            sale.Tepih.PoMjeri,
                            sale.Price,
                            PoMjeriHelper.GetEffectiveWidth(sale.Tepih, sale),
                            PoMjeriHelper.GetEffectiveLength(sale.Tepih, sale),
                            sale.Quantity,
                            sale.Rabat))),
                    PossibleEarnings = DecimalPrecision.Round(group.Sum(sale =>
                        InventoryPricingHelper.CalculateLineTotal(
                            sale.Tepih.PerM2,
                            sale.Tepih.PoMjeri,
                            sale.Price,
                            PoMjeriHelper.GetEffectiveWidth(sale.Tepih, sale),
                            PoMjeriHelper.GetEffectiveLength(sale.Tepih, sale),
                            sale.Quantity)))
                })
                .ToDictionary(sale => sale.SaleDate);
            var refundsByDate = refunds
                .GroupBy(refund => refund.ReturnedAt.Date)
                .ToDictionary(
                    group => group.Key,
                    group => DecimalPrecision.Round(group.Sum(refund => refund.RefundAmount)));

            return salesByDate.Keys
                .Concat(refundsByDate.Keys)
                .Distinct()
                .Select(date =>
                {
                    salesByDate.TryGetValue(date, out var dailySales);
                    refundsByDate.TryGetValue(date, out var refundAmount);
                    return new CustomerDailyParameterViewModel
                    {
                        SaleDate = date,
                        M2Total = dailySales?.M2Total ?? 0m,
                        Quantity = dailySales?.Quantity ?? 0,
                        TotalPrice = DecimalPrecision.Round((dailySales?.TotalPrice ?? 0m) - refundAmount),
                        PossibleEarnings = dailySales?.PossibleEarnings ?? 0m
                    };
                })
                .OrderByDescending(sale => sale.SaleDate)
                .ToList();
        }

        private async Task<CustomerParameterExportData?> GetCustomerParameterExportDataAsync(
            string? customerFullName,
            DateOnly? startDate,
            DateOnly? endDate,
            bool? includeKasmir,
            bool? includeNagrada,
            bool? showM2Total,
            bool? showQuantity,
            bool? showTotalPrice,
            bool? showPossibleEarnings)
        {
            var normalizedCustomerName = TextEncodingHelper.NormalizeInput(customerFullName);
            if (string.IsNullOrWhiteSpace(normalizedCustomerName))
            {
                return null;
            }

            var customerNameKey = normalizedCustomerName.ToUpperInvariant();
            var customerName = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == customerNameKey)
                .Select(sale => sale.CustomerFullName.Trim())
                .FirstOrDefaultAsync();

            if (string.IsNullOrWhiteSpace(customerName))
            {
                return null;
            }

            var includePossibleEarnings = showPossibleEarnings ?? false;
            var columns = BuildCustomerParameterExportColumns(
                showM2Total ?? false,
                showQuantity ?? false,
                (showTotalPrice ?? true) || includePossibleEarnings,
                includePossibleEarnings);

            var dailySales = startDate.HasValue && endDate.HasValue && startDate > endDate
                ? Array.Empty<CustomerDailyParameterViewModel>()
                : await BuildCustomerDailyParametersAsync(
                    customerNameKey,
                    startDate,
                    endDate,
                    WarehouseReportFilter.FromInputs(includeKasmir, includeNagrada));

            return new CustomerParameterExportData(customerName, columns, dailySales);
        }

        private static IReadOnlyList<CustomerParameterExportColumn> BuildCustomerParameterExportColumns(
            bool showM2Total,
            bool showQuantity,
            bool showTotalPrice,
            bool showPossibleEarnings)
        {
            var columns = new List<CustomerParameterExportColumn>
            {
                new(CustomerParameterColumnKeys.SaleDate, Inventar.Resources.Resource.SaleTime)
            };

            if (showM2Total)
            {
                columns.Add(new(CustomerParameterColumnKeys.M2Total, Inventar.Resources.Resource.M2Total));
            }

            if (showQuantity)
            {
                columns.Add(new(CustomerParameterColumnKeys.Quantity, Inventar.Resources.Resource.Quantity));
            }

            if (showTotalPrice)
            {
                columns.Add(new(CustomerParameterColumnKeys.TotalPrice, Inventar.Resources.Resource.TotalPrice));
            }

            if (showPossibleEarnings)
            {
                columns.Add(new(
                    CustomerParameterColumnKeys.PossibleEarnings,
                    Inventar.Resources.Resource.ResourceManager.GetString("PossibleEarningsShort") ?? "Possible Earnings"));
            }

            return columns;
        }

        private static string GetCustomerParameterValue(CustomerDailyParameterViewModel sale, string columnKey) =>
            columnKey switch
            {
                CustomerParameterColumnKeys.SaleDate => sale.SaleDate.ToString("dd-MM-yyyy"),
                CustomerParameterColumnKeys.M2Total => DecimalPrecision.Format(sale.M2Total),
                CustomerParameterColumnKeys.Quantity => sale.Quantity.ToString(CultureInfo.InvariantCulture),
                CustomerParameterColumnKeys.TotalPrice => $"{DecimalPrecision.Format(sale.TotalPrice)} €",
                CustomerParameterColumnKeys.PossibleEarnings => $"{DecimalPrecision.Format(sale.PossibleEarnings)} €",
                _ => string.Empty
            };

        private static string GetCustomerParameterTotalValue(
            IReadOnlyList<CustomerDailyParameterViewModel> dailySales,
            string columnKey) =>
            columnKey switch
            {
                CustomerParameterColumnKeys.SaleDate => Inventar.Resources.Resource.Total,
                CustomerParameterColumnKeys.M2Total => DecimalPrecision.Format(dailySales.Sum(sale => sale.M2Total)),
                CustomerParameterColumnKeys.Quantity => dailySales.Sum(sale => sale.Quantity).ToString(CultureInfo.InvariantCulture),
                CustomerParameterColumnKeys.TotalPrice => $"{DecimalPrecision.Format(dailySales.Sum(sale => sale.TotalPrice))} €",
                CustomerParameterColumnKeys.PossibleEarnings => $"{DecimalPrecision.Format(dailySales.Sum(sale => sale.PossibleEarnings))} €",
                _ => string.Empty
            };

        private static void SetCustomerParameterExcelCellValue(
            IXLCell cell,
            CustomerDailyParameterViewModel sale,
            string columnKey)
        {
            switch (columnKey)
            {
                case CustomerParameterColumnKeys.SaleDate:
                    cell.Value = sale.SaleDate;
                    cell.Style.DateFormat.Format = "dd-MM-yyyy";
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
                    break;
                case CustomerParameterColumnKeys.M2Total:
                    cell.Value = DecimalPrecision.Round(sale.M2Total);
                    cell.Style.NumberFormat.Format = "0.00";
                    break;
                case CustomerParameterColumnKeys.Quantity:
                    cell.Value = sale.Quantity;
                    cell.Style.NumberFormat.Format = "0";
                    break;
                case CustomerParameterColumnKeys.TotalPrice:
                    cell.Value = DecimalPrecision.Round(sale.TotalPrice);
                    cell.Style.NumberFormat.Format = "0.00 \"€\"";
                    break;
                case CustomerParameterColumnKeys.PossibleEarnings:
                    cell.Value = DecimalPrecision.Round(sale.PossibleEarnings);
                    cell.Style.NumberFormat.Format = "0.00 \"€\"";
                    break;
            }
        }

        private static void SetCustomerParameterExcelTotalCellValue(
            IXLCell cell,
            IReadOnlyList<CustomerDailyParameterViewModel> dailySales,
            string columnKey)
        {
            switch (columnKey)
            {
                case CustomerParameterColumnKeys.SaleDate:
                    cell.Value = Inventar.Resources.Resource.Total;
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
                    break;
                case CustomerParameterColumnKeys.M2Total:
                    cell.Value = DecimalPrecision.Round(dailySales.Sum(sale => sale.M2Total));
                    cell.Style.NumberFormat.Format = "0.00";
                    break;
                case CustomerParameterColumnKeys.Quantity:
                    cell.Value = dailySales.Sum(sale => sale.Quantity);
                    cell.Style.NumberFormat.Format = "0";
                    break;
                case CustomerParameterColumnKeys.TotalPrice:
                    cell.Value = DecimalPrecision.Round(dailySales.Sum(sale => sale.TotalPrice));
                    cell.Style.NumberFormat.Format = "0.00 \"€\"";
                    break;
                case CustomerParameterColumnKeys.PossibleEarnings:
                    cell.Value = DecimalPrecision.Round(dailySales.Sum(sale => sale.PossibleEarnings));
                    cell.Style.NumberFormat.Format = "0.00 \"€\"";
                    break;
            }
        }

        private string BuildCustomerParametersDateRangeText(DateOnly? startDate, DateOnly? endDate)
        {
            if (!startDate.HasValue && !endDate.HasValue)
            {
                return string.Empty;
            }

            if (startDate.HasValue && endDate.HasValue)
            {
                return $"{GetLocalizedText("StartDate", "Start Date")}: {startDate.Value:dd-MM-yyyy} - {GetLocalizedText("EndDate", "End Date")}: {endDate.Value:dd-MM-yyyy}";
            }

            return startDate.HasValue
                ? $"{GetLocalizedText("StartDate", "Start Date")}: {startDate.Value:dd-MM-yyyy}"
                : $"{GetLocalizedText("EndDate", "End Date")}: {endDate.Value:dd-MM-yyyy}";
        }

        private static string BuildCustomerParametersFileName(string customerName, string extension)
        {
            var invalidCharacters = Path.GetInvalidFileNameChars();
            var safeCustomerName = string.Concat(customerName.Select(character =>
                invalidCharacters.Contains(character) ? '_' : character));
            return $"Parametri_{safeCustomerName}.{extension}";
        }

        private static string BuildCustomerBalanceSheetFileName(
            string customerName,
            DateOnly startDate,
            DateOnly endDate)
        {
            var invalidCharacters = Path.GetInvalidFileNameChars();
            var safeCustomerName = string.Concat(customerName.Select(character =>
                invalidCharacters.Contains(character) ? '_' : character));
            return $"{safeCustomerName} BILANS IZMEDJU {startDate:dd-MM-yyyy} - {endDate:dd-MM-yyyy}.xlsx";
        }

        private static string BuildClientBalanceSheetsFileName(DateOnly startDate, DateOnly endDate) =>
            $"BILANSI IZMEDJU {startDate:dd-MM-yyyy} - {endDate:dd-MM-yyyy}.xlsx";

        private sealed record CustomerParameterExportColumn(string Key, string Header);

        private sealed record CustomerParameterExportData(
            string CustomerName,
            IReadOnlyList<CustomerParameterExportColumn> Columns,
            IReadOnlyList<CustomerDailyParameterViewModel> DailySales);

        private sealed record CustomerBalanceSheetExportData(
            string CustomerName,
            IReadOnlyList<CustomerBalanceSheetPurchase> Purchases);

        private sealed record CustomerBalanceSheetPurchase(
            DateTime SaleDate,
            string Warehouse,
            decimal TotalPrice);

        private sealed record CustomerSelection(string Name, string Key);

        private static class CustomerParameterColumnKeys
        {
            public const string SaleDate = "sale-date";
            public const string M2Total = "m2-total";
            public const string Quantity = "quantity";
            public const string TotalPrice = "total-price";
            public const string PossibleEarnings = "possible-earnings";
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateCustomerFullName(string? currentFullName, string? updatedFullName)
        {
            var currentName = TextEncodingHelper.NormalizeInput(currentFullName);
            var updatedName = TextEncodingHelper.NormalizeInput(updatedFullName)?.ToUpperInvariant();

            if (string.IsNullOrWhiteSpace(currentName))
            {
                TempData["ErrorMessage"] = GetLocalizedText("CustomerNameNotFound", "Customer was not found.");
                return RedirectToAction(nameof(ClientsList));
            }

            if (string.IsNullOrWhiteSpace(updatedName))
            {
                TempData["ErrorMessage"] = GetLocalizedText("BuyerNameRequired", "Buyer name is required.");
                return RedirectToAction(nameof(ClientsList));
            }

            if (updatedName.Length > 50)
            {
                TempData["ErrorMessage"] = GetLocalizedText("BuyerNameTooLong", "Buyer name cannot be longer than 50 characters.");
                return RedirectToAction(nameof(ClientsList));
            }

            var currentNameKey = currentName.ToUpperInvariant();
            var updatedNameKey = updatedName.ToUpperInvariant();
            var customerExists = await _context.Prodaje
                .AsNoTracking()
                .AnyAsync(sale =>
                    !sale.Disabled &&
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == currentNameKey);

            if (!customerExists)
            {
                TempData["ErrorMessage"] = GetLocalizedText("CustomerNameNotFound", "Customer was not found.");
                return RedirectToAction(nameof(ClientsList));
            }

            if (currentNameKey != updatedNameKey && await CustomerNameAlreadyExistsAsync(updatedNameKey, currentNameKey))
            {
                TempData["ErrorMessage"] = GetLocalizedText("BuyerNameAlreadyExists", "A buyer with this name already exists.");
                return RedirectToAction(nameof(ClientsList));
            }

            try
            {
                var executionStrategy = _context.Database.CreateExecutionStrategy();
                await executionStrategy.ExecuteAsync(async () =>
                {
                    await using var transaction = await _context.Database.BeginTransactionAsync();

                    // Customer names are used as the shared customer key in these legacy records.
                    // Keep the entities tracked so each affected sale is included in the business audit log.
                    var sales = await _context.Prodaje
                        .Where(sale => sale.CustomerFullName != null && sale.CustomerFullName.Trim().ToUpper() == currentNameKey)
                        .ToListAsync();
                    var customers = await _context.Kupci
                        .Where(customer => customer.CustomerFullName != null && customer.CustomerFullName.Trim().ToUpper() == currentNameKey)
                        .ToListAsync();
                    var debts = await _context.Dugovanja
                        .Where(debt => debt.CustomerFullName != null && debt.CustomerFullName.Trim().ToUpper() == currentNameKey)
                        .ToListAsync();
                    var payments = await _context.Placanja
                        .Where(payment => payment.CustomerName != null && payment.CustomerName.Trim().ToUpper() == currentNameKey)
                        .ToListAsync();
                    var customerRabats = await _context.CustomerProductRabats
                        .Where(rabat => rabat.CustomerFullName != null && rabat.CustomerFullName.Trim().ToUpper() == currentNameKey)
                        .ToListAsync();
                    var refunds = await _context.CustomerProductRefunds
                        .Where(refund => refund.CustomerFullName.Trim().ToUpper() == currentNameKey)
                        .ToListAsync();

                    foreach (var sale in sales)
                    {
                        sale.CustomerFullName = updatedName;
                    }

                    foreach (var customer in customers)
                    {
                        customer.CustomerFullName = updatedName;
                    }

                    foreach (var debt in debts)
                    {
                        debt.CustomerFullName = updatedName;
                    }

                    foreach (var payment in payments)
                    {
                        payment.CustomerName = updatedName;
                    }

                    foreach (var customerRabat in customerRabats)
                    {
                        customerRabat.CustomerFullName = updatedName;
                    }

                    foreach (var refund in refunds)
                    {
                        refund.CustomerFullName = updatedName;
                    }

                    await _context.SaveChangesAsync();

                    await transaction.CommitAsync();
                });

                TempData["SuccessMessage"] = GetLocalizedText("CustomerNameUpdated", "Customer name updated.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not update customer name from {CurrentCustomerName} to {UpdatedCustomerName}.", currentName, updatedName);
                TempData["ErrorMessage"] = GetLocalizedText("UnableToSaveChanges", "Unable to save changes.");
            }

            return RedirectToAction(nameof(ClientsList));
        }

        public IActionResult Index()
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                TempData["ShowInitialPageLoader"] = true;
                return RedirectToAction("Index", "InventoryItem");
            }

            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Index(LoginViewModel LoginViewModel)
        {
            if (!ModelState.IsValid) return View(LoginViewModel);

            try
            {
                const string genericLoginErrorMessage = "Invalid login attempt. Please try again.";
                var user = await _userManager.FindByEmailAsync(LoginViewModel.EmailAddress);

                if (user != null)
                {
                    var result = await _signInManager.PasswordSignInAsync(user, LoginViewModel.Password, false, true);
                    if (result.Succeeded)
                    {
                        ViewBag.FullName = $"{user.FirstName} {user.LastName}";
                        TempData["ShowInitialPageLoader"] = true;
                        return RedirectToAction("Index", "InventoryItem");
                    }

                    if (result.IsLockedOut)
                    {
                        TempData["Error"] = "This account is temporarily locked. Please try again later.";
                        _logger.LogWarning("User account locked out after repeated failed sign-in attempts for email {Email}.", LoginViewModel.EmailAddress);
                        return View(LoginViewModel);
                    }
                }

                TempData["Error"] = genericLoginErrorMessage;
                _logger.LogWarning("Failed login attempt for email {Email}.", LoginViewModel.EmailAddress);
                return View(LoginViewModel);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occurred during login for email: {Email}", LoginViewModel.EmailAddress);
                TempData["Error"] = "An unexpected error occurred. Please try again later.";
                return View(LoginViewModel);
            }
        }
        [Authorize(Roles = "admin,superadmin")]
        public IActionResult Register()
        {
            ViewData["ActivePage"] = "Register";
            var response = new RegisterViewModel();
            return View(response);
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(RegisterViewModel registerViewModel)
        {
            if (!ModelState.IsValid) return View(registerViewModel);

            var allowedRoles = User.IsInRole("superadmin")
                ? new[] { "user", "employee", "admin", "superadmin" }
                : new[] { "user", "employee", "admin" };

            if (!allowedRoles.Contains(registerViewModel.UserRole, StringComparer.OrdinalIgnoreCase))
            {
                ModelState.AddModelError(nameof(registerViewModel.UserRole), "Selected role is not allowed.");
                return View(registerViewModel);
            }

            try
            {
                var user = await _userManager.FindByEmailAsync(registerViewModel.EmailAddress);

                if (user != null)
                {
                    TempData["Error"] = "This email address is already in use";
                    _logger.LogWarning("Tried to create new user with an email address that's already in use: {Email}", registerViewModel.EmailAddress);
                    return View(registerViewModel);
                }

                var normalizedRole = registerViewModel.UserRole.Trim().ToLowerInvariant();
                if (normalizedRole == "user" && !HasValidUserInventoryVisibility(
                        registerViewModel.CanViewKasmirWarehouse,
                        registerViewModel.CanViewNagradaWarehouse,
                        registerViewModel.CanViewUnitProducts,
                        registerViewModel.CanViewM2Products))
                {
                    ModelState.AddModelError(nameof(registerViewModel.CanViewKasmirWarehouse), GetUserInventoryVisibilityValidationMessage());
                    return View(registerViewModel);
                }

                var newUser = new AppUser()
                {
                    FirstName = registerViewModel.FirstName,
                    LastName = registerViewModel.LastName,
                    Email = registerViewModel.EmailAddress,
                    UserName = registerViewModel.EmailAddress,
                    CanViewProductGallery = normalizedRole is "user" or "employee" && registerViewModel.CanViewProductGallery,
                    CanViewGeneralPrices = normalizedRole == "employee" && registerViewModel.CanViewGeneralPrices,
                    CanViewSales = normalizedRole == "employee" && registerViewModel.CanViewSales,
                    CanViewSimilarProductPrice = normalizedRole == "employee" && registerViewModel.CanViewSimilarProductPrice,
                    CanViewInventoryTotals = normalizedRole == "employee" && registerViewModel.CanViewInventoryTotals,
                    CanViewKasmirWarehouse = normalizedRole != "user" || registerViewModel.CanViewKasmirWarehouse,
                    CanViewNagradaWarehouse = normalizedRole != "user" || registerViewModel.CanViewNagradaWarehouse,
                    CanViewUnitProducts = normalizedRole != "user" || registerViewModel.CanViewUnitProducts,
                    CanViewM2Products = normalizedRole != "user" || registerViewModel.CanViewM2Products
                };

                var newUserResponse = await _userManager.CreateAsync(newUser, registerViewModel.Password);

                if (newUserResponse.Succeeded)
                {
                    await _userManager.AddToRoleAsync(newUser, registerViewModel.UserRole);
                    await _userManager.AddClaimAsync(newUser, new Claim(ClaimTypes.GivenName, registerViewModel.FirstName));
                    await _userManager.AddClaimAsync(newUser, new Claim(ClaimTypes.Surname, registerViewModel.LastName));

                    return RedirectToAction("Index", "Home");
                }
                else
                {
                    foreach (var error in newUserResponse.Errors)
                    {
                        ModelState.AddModelError(string.Empty, error.Description);
                    }
                    _logger.LogError("Error occurred during creation of a new user for email {Email}", registerViewModel.EmailAddress);
                    return View(registerViewModel);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred during user registration for email {Email}", registerViewModel.EmailAddress);
                TempData["Error"] = "An unexpected error occurred during registration. Please try again later.";
                return View(registerViewModel);
            }
        }

        [HttpPost]
        [Authorize]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            try
            {
                var liveCartCode = HttpContext.Session.GetString(LiveCartDisplaySessionKeys.Code);
                if (!string.IsNullOrWhiteSpace(liveCartCode))
                {
                    _liveCartDisplayService.EndSession(liveCartCode);
                }

                HttpContext.Session.Remove(LiveCartDisplaySessionKeys.Code);
                HttpContext.Session.Remove(LiveCartDisplaySessionKeys.DeviceId);
                await _signInManager.SignOutAsync();
                _sessionService.ClearScannedProducts(HttpContext.Session);
                return RedirectToAction("Index", "Home");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occurred during logout.");
                TempData["Error"] = "An error occurred while logging out. Please try again.";
                return RedirectToAction("Index", "Home");
            }
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult ForgotPassword()
        {
            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
        {
            if (!ModelState.IsValid)
                return View(model);

            var user = await _userManager.FindByEmailAsync(model.Email);
            if (user == null)
            {
                // User not found; don't reveal this to the client
                return RedirectToAction("ForgotPasswordConfirmation");
            }

            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var resetLink = Url.Action("ResetPassword", "Home", new { token, userId = user.Id }, Request.Scheme);

            await _emailSender.SendEmailAsync(model.Email, "Reset Password", $"Reset your password by clicking <a href='{resetLink}'>here</a>");

            return RedirectToAction("ForgotPasswordConfirmation");
        }

        public IActionResult ForgotPasswordConfirmation()
        {
            return View();
        }

        [HttpGet]
        [AllowAnonymous]
        public IActionResult ResetPassword(string token, string userId)
        {
            if (token == null || userId == null)
                return BadRequest("Invalid password reset token.");

            var model = new ResetPasswordViewModel { Token = token, UserId = userId };
            return View(model);
        }

        [HttpPost]
        [AllowAnonymous]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
        {
            if (!ModelState.IsValid)
                return View(model);

            var user = await _userManager.FindByIdAsync(model.UserId);
            if (user == null)
            {
                // User not found; don't reveal this to the client
                return RedirectToAction("ResetPasswordConfirmation");
            }

            var result = await _userManager.ResetPasswordAsync(user, model.Token, model.Password);
            if (result.Succeeded)
                return RedirectToAction("ResetPasswordConfirmation");

            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }

            return View(model);
        }

        [HttpGet]
        public IActionResult ResetPasswordConfirmation()
        {
            return View();
        }

        public IActionResult Privacy()
        {
            return View();
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(string email, string newPassword)
        {
            try
            {
                var user = await _userManager.FindByEmailAsync(email);
                if (user == null)
                {
                    _logger.LogWarning("Tried to change a password but something went wrong trying to find an user by email: {Email}", email);
                    return NotFound("Couldn't find an user with provided email!");
                }

                var roles = await _userManager.GetRolesAsync(user);
                if (roles.Contains("superadmin", StringComparer.OrdinalIgnoreCase) && !User.IsInRole("superadmin"))
                {
                    _logger.LogWarning("Non-superadmin user attempted to reset the password of a superadmin account: {Email}", email);
                    TempData["ErrorMessage"] = "You are not allowed to reset this account password.";
                    return RedirectToAction(nameof(AllAccounts));
                }

                var token = await _userManager.GeneratePasswordResetTokenAsync(user);
                var result = await _userManager.ResetPasswordAsync(user, token, newPassword);

                if (result.Succeeded)
                {
                    TempData["SuccessMessage"] = $"Password reset for {email} was successful.";
                }
                else
                {
                    TempData["ErrorMessage"] = $"Failed to reset password: {string.Join(", ", result.Errors.Select(e => e.Description))}";
                    _logger.LogWarning("Reseting password failed!");
                    return RedirectToAction(nameof(AllAccounts));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occurred while resetting password for {Email}", email);
                TempData["ErrorMessage"] = "An unexpected error occurred while resetting the password.";
                return RedirectToAction(nameof(AllAccounts));

            }

            return RedirectToAction(nameof(AllAccounts));
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateUserPermissions(UpdateUserPermissionsViewModel model)
        {
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = "Invalid account permissions request.";
                return RedirectToAction(nameof(AllAccounts));
            }

            var user = await _userManager.FindByEmailAsync(model.Email);
            if (user == null)
            {
                TempData["ErrorMessage"] = "User not found.";
                return RedirectToAction(nameof(AllAccounts));
            }

            var roles = await _userManager.GetRolesAsync(user);
            var isEmployee = roles.Contains("employee", StringComparer.OrdinalIgnoreCase);
            var isUser = roles.Contains("user", StringComparer.OrdinalIgnoreCase);

            if (!isEmployee && !isUser)
            {
                TempData["ErrorMessage"] = "Permissions can only be changed for User or Employee accounts.";
                return RedirectToAction(nameof(AllAccounts));
            }

            if (isUser && !HasValidUserInventoryVisibility(
                    model.CanViewKasmirWarehouse,
                    model.CanViewNagradaWarehouse,
                    model.CanViewUnitProducts,
                    model.CanViewM2Products))
            {
                TempData["ErrorMessage"] = GetUserInventoryVisibilityValidationMessage();
                return RedirectToAction(nameof(AllAccounts));
            }

            user.CanViewProductGallery = model.CanViewProductGallery;
            user.CanViewGeneralPrices = isEmployee && model.CanViewGeneralPrices;
            user.CanViewSales = isEmployee && model.CanViewSales;
            user.CanViewSimilarProductPrice = isEmployee && model.CanViewSimilarProductPrice;
            user.CanViewInventoryTotals = isEmployee && model.CanViewInventoryTotals;
            user.CanViewKasmirWarehouse = !isUser || model.CanViewKasmirWarehouse;
            user.CanViewNagradaWarehouse = !isUser || model.CanViewNagradaWarehouse;
            user.CanViewUnitProducts = !isUser || model.CanViewUnitProducts;
            user.CanViewM2Products = !isUser || model.CanViewM2Products;

            var result = await _userManager.UpdateAsync(user);
            if (result.Succeeded)
            {
                TempData["SuccessMessage"] = $"Permissions updated for {user.Email}.";
            }
            else
            {
                TempData["ErrorMessage"] = $"Failed to update permissions: {string.Join(", ", result.Errors.Select(error => error.Description))}";
            }

            return RedirectToAction(nameof(AllAccounts));
        }

        [HttpPost]
        [Authorize(Roles = "admin,superadmin")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteUser(string email)
        {
            try
            {
                var user = await _userManager.FindByEmailAsync(email);
                if (user == null)
                {
                    TempData["ErrorMessage"] = "User not found.";
                    _logger.LogWarning("Tried to delete an user, but something went wrong trying to find an user by email: {Email}", email);
                    return RedirectToAction("AllAccounts");
                }

                var roles = await _userManager.GetRolesAsync(user);
                if (roles.Contains("superadmin", StringComparer.OrdinalIgnoreCase) && !User.IsInRole("superadmin"))
                {
                    _logger.LogWarning("Non-superadmin user attempted to delete a superadmin account: {Email}", email);
                    TempData["ErrorMessage"] = "You are not allowed to delete this account.";
                    return RedirectToAction("AllAccounts");
                }

                var result = await _userManager.DeleteAsync(user);

                if (result.Succeeded)
                {
                    TempData["SuccessMessage"] = "User successfully deleted.";
                }
                else
                {
                    TempData["ErrorMessage"] = $"Failed to delete user: {string.Join(", ", result.Errors.Select(e => e.Description))}";
                    _logger.LogError("Deleting user failed!");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "An error occurred while deleting user with email {Email}", email);
                TempData["ErrorMessage"] = "An unexpected error occurred while trying to delete the user.";
            }

            return RedirectToAction("AllAccounts");
        }


        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(); // Views/Home/Error.cshtml
            //return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }

        public IActionResult ChangeLanguage(string? lang)
        {
            try
            {
                var cultureName = LocalizationSettings.GetSupportedCultureOrDefault(lang);

                if (!LocalizationSettings.TryGetSupportedCulture(lang, out _))
                {
                    _logger.LogWarning("Unsupported culture change requested: {Lang}", lang);
                }

                CultureInfo.CurrentCulture = LocalizationSettings.CreateCultureInfo(cultureName);
                CultureInfo.CurrentUICulture = LocalizationSettings.CreateCultureInfo(cultureName);

                var cookieOptions = new CookieOptions
                {
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax
                };

                Response.Cookies.Append(
                    CookieRequestCultureProvider.DefaultCookieName,
                    CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(cultureName)),
                    cookieOptions);

                Response.Cookies.Append("Language", cultureName, cookieOptions);

                return Redirect(GetSafeReturnUrl());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error occurred while changing language to {Lang}", lang);
                TempData["ErrorMessage"] = "Could not change language due to an unexpected error.";
            }

            return Redirect(GetSafeReturnUrl());
        }

        private string GetSafeReturnUrl()
        {
            var referer = Request.GetTypedHeaders().Referer;
            if (referer is not null &&
                Uri.TryCreate($"{Request.Scheme}://{Request.Host}", UriKind.Absolute, out var currentRequestUri) &&
                string.Equals(referer.Host, currentRequestUri.Host, StringComparison.OrdinalIgnoreCase))
            {
                var localUrl = referer.PathAndQuery + referer.Fragment;
                if (Url.IsLocalUrl(localUrl))
                {
                    return localUrl;
                }
            }

            return Url.Action("Index", "Home") ?? "/";
        }

        private async Task<bool> CustomerNameAlreadyExistsAsync(string updatedNameKey, string currentNameKey)
        {
            var matchingCustomerNameExists = await _context.Prodaje
                .AsNoTracking()
                .AnyAsync(sale =>
                    sale.CustomerFullName != null &&
                    sale.CustomerFullName.Trim().ToUpper() == updatedNameKey &&
                    sale.CustomerFullName.Trim().ToUpper() != currentNameKey);

            if (matchingCustomerNameExists)
            {
                return true;
            }

            matchingCustomerNameExists = await _context.Kupci
                .AsNoTracking()
                .AnyAsync(customer =>
                    customer.CustomerFullName != null &&
                    customer.CustomerFullName.Trim().ToUpper() == updatedNameKey &&
                    customer.CustomerFullName.Trim().ToUpper() != currentNameKey);

            if (matchingCustomerNameExists)
            {
                return true;
            }

            matchingCustomerNameExists = await _context.Dugovanja
                .AsNoTracking()
                .AnyAsync(debt =>
                    debt.CustomerFullName != null &&
                    debt.CustomerFullName.Trim().ToUpper() == updatedNameKey &&
                    debt.CustomerFullName.Trim().ToUpper() != currentNameKey);

            if (matchingCustomerNameExists)
            {
                return true;
            }

            matchingCustomerNameExists = await _context.Placanja
                .AsNoTracking()
                .AnyAsync(payment =>
                    payment.CustomerName != null &&
                    payment.CustomerName.Trim().ToUpper() == updatedNameKey &&
                    payment.CustomerName.Trim().ToUpper() != currentNameKey);

            if (matchingCustomerNameExists)
            {
                return true;
            }

            return await _context.CustomerProductRabats
                .AsNoTracking()
                .AnyAsync(rabat =>
                    rabat.CustomerFullName != null &&
                    rabat.CustomerFullName.Trim().ToUpper() == updatedNameKey &&
                    rabat.CustomerFullName.Trim().ToUpper() != currentNameKey);
        }

        private static string GetLocalizedText(string key, string fallback)
        {
            return Inventar.Resources.Resource.ResourceManager.GetString(key) ?? fallback;
        }

        [HttpGet]
        public IActionResult ThrowError()
        {
            throw new InvalidOperationException("Test exception for global error handler.");
        }
    }
}
