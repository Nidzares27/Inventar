using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Element;
using iText.IO.Image;
using Microsoft.AspNetCore.Mvc;
using iText.Layout.Properties;
using iText.Layout.Borders;
using iText.IO.Font.Constants;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using Inventar.Data;
using Microsoft.EntityFrameworkCore;
using Inventar.ViewModels.Shared;
using iText.Kernel.Geom;
using Inventar.ViewModels.Buyer.DTO;
using Inventar.ViewModels.Sales.DTO;
using Inventar.ViewModels.Inventory.DTO;
using iText.IO.Font;
using static iText.Kernel.Font.PdfFontFactory;
using Path = System.IO.Path;
using Inventar.Models;
using Inventar.ViewModels.Inventory;
using Inventar.ViewModels.Pdf;
using Inventar.Utils;
using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using ClosedXML.Excel;
using System.Globalization;
using System.Text;
using Inventar.Interfaces;

namespace Inventar.Controllers
{
    [Authorize]
    public class PdfController : Controller
    {
        private readonly HttpClient _httpClient;
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<PdfController> _logger;
        private readonly IQrLabelPdfService _qrLabelPdfService;

        public PdfController(
            HttpClient httpClient,
            ApplicationDbContext context,
            IWebHostEnvironment env,
            ILogger<PdfController> logger,
            IQrLabelPdfService qrLabelPdfService)
        {
            _httpClient = httpClient;
            this._context = context;
            this._env = env;
            this._logger = logger;
            _qrLabelPdfService = qrLabelPdfService;
        }

        [HttpGet("generate-cloudinary-image-pdf")]
        public async Task<IActionResult> GenerateCloudinaryImagePdf(int id)
        {
            var tepih = await _context.Tepisi.FindAsync(id);
            if (tepih == null)
            {
                _logger.LogError("Couldn't find a product with an ID: {id} for generating Cloudinary image!", id);
                return NotFound("Product not found!");
            }

            try
            {
                var pdfBytes = await _qrLabelPdfService.GenerateAsync([tepih]);
                return File(pdfBytes, "application/pdf", BuildQrLabelPdfFileName(tepih));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Cloudinary image PDF for product {Id}.", id);
                return StatusCode(500, "An error occurred while generating the QR code PDF.");
            }
        }

        [HttpGet("generate-cloudinary-image-pdf-batch")]
        public async Task<IActionResult> GenerateCloudinaryImagePdfBatch(string ids)
        {
            if (string.IsNullOrWhiteSpace(ids))
            {
                return BadRequest("Product IDs are required.");
            }

            var parsedIds = ids
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => int.TryParse(value, out var parsed) ? parsed : (int?)null)
                .Where(value => value.HasValue)
                .Select(value => value!.Value)
                .Distinct()
                .ToList();

            if (parsedIds.Count == 0)
            {
                return BadRequest("No valid product IDs were provided.");
            }

            var products = await _context.Tepisi
                .Where(product => parsedIds.Contains(product.Id))
                .OrderBy(product => product.Id)
                .ToListAsync();

            if (products.Count == 0)
            {
                return NotFound("Products not found.");
            }

            try
            {
                var pdfBytes = await _qrLabelPdfService.GenerateAsync(products);
                var fileName = products.Count == 1
                    ? BuildQrLabelPdfFileName(products[0])
                    : BuildQrLabelPdfFileName(
                        $"{BuildQrLabelDescription(products[0])}#batch#{products.Count}");
                return File(pdfBytes, "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Cloudinary image batch PDF for products {Ids}.", ids);
                return StatusCode(500, "An error occurred while generating the QR code PDF.");
            }
        }

        private async Task<byte[]> GenerateQrLabelPdfAsync(IReadOnlyCollection<Tepih> tepisi)
        {
            using var memoryStream = new MemoryStream();

            float MmToPt(float mm) => mm * 2.8346457f;

            var pageSize = new PageSize(
                MmToPt(80),
                MmToPt(40)
            );
            using var writer = new PdfWriter(memoryStream);
            using var pdf = new PdfDocument(writer);

            pdf.SetDefaultPageSize(pageSize);

            using var document = new Document(pdf);
            document.SetMargins(3, 4, 3, 4);

            string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
            if (!System.IO.File.Exists(fontPath))
            {
                _logger.LogError("Font file missing at {Path}", fontPath);
                throw new FileNotFoundException("Font file not found.", fontPath);
            }

            PdfFont font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
            document.SetFont(font);

            var orderedProducts = tepisi.OrderBy(product => product.Id).ToList();
            for (var index = 0; index < orderedProducts.Count; index++)
            {
                var tepih = orderedProducts[index];
                if (string.IsNullOrWhiteSpace(tepih.QRCodeUrl))
                {
                    throw new InvalidOperationException($"QR code URL is missing for product {tepih.Id}.");
                }

                var imageBytes = await LoadQrCodeBytesAsync(tepih);
                var labelTable = new Table(UnitValue.CreatePercentArray(new float[] { 55, 45 }))
                    .UseAllAvailableWidth()
                    .SetBorder(Border.NO_BORDER);

                var textCell = new Cell()
                    .SetBorder(Border.NO_BORDER)
                    .SetPaddingTop(8.0f)
                    .SetPaddingBottom(2.2f)
                    .SetPaddingLeft(8.0f)
                    .SetPaddingRight(0.45f)
                    .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                    .SetTextAlignment(TextAlignment.LEFT);

                var labelLines = BuildQrLabelLines(tepih);
                var sizeLine = BuildQrLabelSizeLine(tepih);
                for (var lineIndex = 0; lineIndex < labelLines.Count; lineIndex++)
                {
                    var labelFontSize = lineIndex == 0 ? 10.0f : 9.2f;
                    var valueFontSize = lineIndex == 0 ? 10.0f : 9.2f;
                    if (!string.IsNullOrWhiteSpace(sizeLine) &&
                        string.Equals(labelLines[lineIndex], sizeLine, StringComparison.Ordinal))
                    {
                        valueFontSize += 1.5f;
                    }

                    var paragraph = new Paragraph()
                        .SetMargin(0)
                        .SetMarginBottom(lineIndex < labelLines.Count - 1 ? 1.5f : 0)
                        .SetMultipliedLeading(1.15f);

                    AppendQrLabelLine(paragraph, labelLines[lineIndex], labelFontSize, valueFontSize);

                    textCell.Add(paragraph);
                }

                var imgData = ImageDataFactory.Create(imageBytes);
                var image = new Image(imgData)
                    .ScaleToFit(
                        MmToPt(31.5f),
                        MmToPt(31.5f))
                    .SetHorizontalAlignment(HorizontalAlignment.CENTER);

                var imageCell = new Cell()
                    .SetBorder(Border.NO_BORDER)
                    .SetPaddingTop(8.0f)
                    .SetPaddingBottom(2.2f)
                    .SetPaddingLeft(0.45f)
                    .SetPaddingRight(2.2f)
                    .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .Add(image);

                labelTable.AddCell(textCell);
                labelTable.AddCell(imageCell);

                document.Add(labelTable);

                if (index < orderedProducts.Count - 1)
                {
                    document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
                }
            }

            document.Close();
            return memoryStream.ToArray();
        }

        private async Task<byte[]> LoadQrCodeBytesAsync(Tepih tepih)
        {
            if (QrCodeStorageHelper.TryMapLocalUrlToFilePath(_env.WebRootPath, tepih.QRCodeUrl, out var localFilePath))
            {
                if (!System.IO.File.Exists(localFilePath))
                {
                    throw new InvalidOperationException($"Local QR code image is missing for product {tepih.Id}.");
                }

                return await System.IO.File.ReadAllBytesAsync(localFilePath);
            }

            using var response = await _httpClient.GetAsync(tepih.QRCodeUrl);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Could not retrieve the QR code image for product {tepih.Id}.");
            }

            return await response.Content.ReadAsByteArrayAsync();
        }

        private string BuildLegacyQrDescription(Tepih tepih)
        {
            return $"{tepih.Name.ToUpper().Trim() ?? ""}/{tepih.Model.ToUpper().Trim() ?? ""}/" +
                   $"{tepih.Width?.ToString("0.##")}/{tepih.Length?.ToString("0.##")}/" +
                   $"{tepih.Color.ToUpper().Trim() ?? ""}" +
                   $"{(string.IsNullOrWhiteSpace(tepih.UnID) ? string.Empty : $"/{tepih.UnID}")}";
        }

        private static string BuildQrLabelDescription(Tepih tepih)
        {
            return $"{tepih.Name.ToUpper().Trim() ?? ""}/{tepih.Model.ToUpper().Trim() ?? ""}/" +
                   $"{tepih.Width?.ToString("0.##")}/{tepih.Length?.ToString("0.##")}/" +
                   $"{tepih.Color.ToUpper().Trim() ?? ""}" +
                   $"{(string.IsNullOrWhiteSpace(tepih.UnID) ? string.Empty : $"/{tepih.UnID}")}";
        }

        private static List<string> BuildQrLabelLines(Tepih tepih)
        {
            var lines = new List<string>();

            void AddIfPresent(string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    lines.Add(value.Trim().ToUpperInvariant());
                }
            }

            AddIfPresent(tepih.Name);

            if (!string.IsNullOrWhiteSpace(tepih.Model))
            {
                lines.Add($"Model: {tepih.Model.Trim().ToUpperInvariant()}");
            }

            var sizeLine = BuildQrLabelSizeLine(tepih);
            if (!string.IsNullOrWhiteSpace(sizeLine))
            {
                lines.Add(sizeLine);
            }

            AddIfPresent(tepih.Color);

            if (!string.IsNullOrWhiteSpace(tepih.UnID))
            {
                lines.Add($"UnID: {tepih.UnID.Trim().ToUpperInvariant()}");
            }

            return lines;
        }

        private static string BuildQrLabelSizeLine(Tepih tepih)
        {
            var width = tepih.Width?.ToString("0.##");
            var length = tepih.Length?.ToString("0.##");

            if (!string.IsNullOrWhiteSpace(width) && !string.IsNullOrWhiteSpace(length))
            {
                return $"{width} X {length}";
            }

            return string.IsNullOrWhiteSpace(width)
                ? length ?? string.Empty
                : width;
        }

        private static void AppendQrLabelLine(Paragraph paragraph, string line, float labelFontSize, float valueFontSize)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            var separatorIndex = line.IndexOf(':');
            if (separatorIndex <= -1)
            {
                paragraph.Add(new Text(line)
                    .SetFontSize(valueFontSize)
                    .SimulateBold());
                return;
            }

            var label = line[..(separatorIndex + 1)];
            var value = line[(separatorIndex + 1)..].TrimStart();

            paragraph.Add(new Text(label)
                .SetFontSize(labelFontSize));

            if (!string.IsNullOrWhiteSpace(value))
            {
                paragraph.Add(new Text($" {value}")
                    .SetFontSize(valueFontSize)
                    .SimulateBold());
            }
        }

        private static string BuildQrLabelPdfFileName(Tepih tepih)
        {
            return BuildQrLabelPdfFileName(BuildQrLabelDescription(tepih));
        }

        private static string BuildQrLabelPdfFileName(string labelText)
        {
            const string fallbackFileName = "QRCodeLabel";

            var sanitized = string.IsNullOrWhiteSpace(labelText)
                ? fallbackFileName
                : labelText.Trim();

            sanitized = sanitized
                .Replace("/", "#", StringComparison.Ordinal)
                .Replace("\\", "#", StringComparison.Ordinal);

            foreach (var invalidChar in Path.GetInvalidFileNameChars())
            {
                sanitized = sanitized.Replace(invalidChar, '_');
            }

            sanitized = sanitized.Trim();
            if (string.IsNullOrWhiteSpace(sanitized))
            {
                sanitized = fallbackFileName;
            }

            if (sanitized.Length > 180)
            {
                sanitized = sanitized[..180].TrimEnd();
            }

            return $"{sanitized}.pdf";
        }

        [NonAction]
        private async Task<IActionResult> LegacyGenerateCloudinaryImagePdf(int id)
        {
            var tepih = await _context.Tepisi.FindAsync(id);
            if (tepih == null)
            {
                _logger.LogError("Couldn't find a product with an ID: {id} for generating Cloudinary image!", id);
                return NotFound("Product not found!");
            }

            if (string.IsNullOrWhiteSpace(tepih.QRCodeUrl))
            {
                _logger.LogError("QR code URL is missing for a product with an ID: {id} for generating Cloudinary image!", id);
                return BadRequest("QR code URL is missing!");
            }

            byte[] imageBytes;
            try
            {
                imageBytes = await LoadQrCodeBytesAsync(tepih);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error retrieving QR code image.");
                return StatusCode(500, $"Error retrieving image: {ex.Message}");
            }

            using var memoryStream = new MemoryStream();

            float MmToPt(float mm) => mm * 2.8346457f; //ADDED

            var pageSize = new PageSize(
                MmToPt(80),   // 100 mm = 283.46 pt
                MmToPt(40)     // 50 mm = 141.73 pt
            );
            using var writer = new PdfWriter(memoryStream);
            using var pdf = new PdfDocument(writer);

            pdf.SetDefaultPageSize(pageSize);//ADDED

            var document = new Document(pdf);

            document.SetMargins(2, 5, 2, 5); // small label margins ADDED

            string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
            if (!System.IO.File.Exists(fontPath))
            {
                _logger.LogError("Font file missing at {Path}", fontPath);
                return StatusCode(500, "Font file not found.");
            }

            PdfFont font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
            document.SetFont(font);

            // Build description line
            var description = BuildLegacyQrDescription(tepih);

            var paragraph = new Paragraph(description)
                .SetFontSize(8)//12 MODIFED
                .SimulateBold()
                .SetMarginBottom(5) //10 MODIFIED
                .SetTextAlignment(TextAlignment.CENTER);

            document.Add(paragraph);

            try
            {
                var imgData = ImageDataFactory.Create(imageBytes);
                var image = new Image(imgData)
                    .ScaleToFit(
                        MmToPt(25),
                        MmToPt(25)
                    )
                    //.ScaleToFit(200, 200)
                    .SetHorizontalAlignment(iText.Layout.Properties.HorizontalAlignment.CENTER);

                document.Add(image);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error rendering QR code image!");
                return StatusCode(500, $"Image rendering error: {ex.Message}");
            }

            document.Close();

            //return File(memoryStream.ToArray(), "application/pdf", $"CloudinaryImage_{tepih.Id}.pdf");
            return File(memoryStream.ToArray(), "application/pdf", $"{description}.pdf");

        }

        public async Task<IActionResult> ExportBuyerActivity(int buyerId, DateTime? startDate, DateTime? endDate)
        {
            var buyer = await _context.Kupci.FirstOrDefaultAsync(k => k.Id == buyerId);
            if (buyer == null) {
                _logger.LogError("Couldn't find a buyer with provided id {buyerId}", buyerId);
                return NotFound("Couldn't find a buyer with provided id!");
            } 

            var paymentsQuery = _context.Placanja
                .Where(p => p.CustomerName == buyer.CustomerFullName);

            var salesQuery = _context.Prodaje
                .Include(p => p.Tepih)
                .Where(p => p.CustomerFullName == buyer.CustomerFullName);

            var debtsQuery = _context.Dugovanja
                .Where(p => p.CustomerFullName == buyer.CustomerFullName);

            var pastPaymentsQuery = paymentsQuery;
            var pastSalesQuery = salesQuery;
            var pastDebtsQuery = debtsQuery;

            var endDateModified = new DateTime();
            if (endDate != null)
            {
                endDateModified = endDate.Value.AddHours(23).AddMinutes(59).AddSeconds(59);
            }

            if (startDate.HasValue)
            {
                paymentsQuery = paymentsQuery.Where(p => p.PaymentTime >= startDate.Value);
                salesQuery = salesQuery.Where(p => p.VrijemeProdaje >= startDate.Value);
                debtsQuery = debtsQuery.Where(p => p.DebtTime >= startDate.Value);
                pastPaymentsQuery = pastPaymentsQuery.Where(p => p.PaymentTime < startDate.Value);
                pastSalesQuery = pastSalesQuery.Where(p => p.VrijemeProdaje < startDate.Value);
                pastDebtsQuery = pastDebtsQuery.Where(p => p.DebtTime < startDate.Value);
            }

            if (endDate.HasValue)
            {
                paymentsQuery = paymentsQuery.Where(p => p.PaymentTime <= endDateModified);
                salesQuery = salesQuery.Where(p => p.VrijemeProdaje <= endDateModified);
                debtsQuery = debtsQuery.Where(p => p.DebtTime <= endDateModified);
            }

            var payments = await paymentsQuery.ToListAsync();
            var sales = await salesQuery.ToListAsync();
            var pastPayments = await pastPaymentsQuery.ToListAsync();
            var pastSales = await pastSalesQuery.ToListAsync();
            var debts = await debtsQuery.ToListAsync();
            var pastDebts = await pastDebtsQuery.ToListAsync();

            var groupedSales = sales
                .GroupBy(p => new { p.VrijemeProdaje, p.Prodavac })
                .Select(g => new BuyerActivityItem
                {
                    ActivityTime = g.Key.VrijemeProdaje,
                    Type = "Sale",
                    Amount = g.Sum(prodaja =>
                        prodaja.Tepih.PerM2
                            ? prodaja.Rabat != null || prodaja.Rabat > 0 ? (prodaja.Price * ((((decimal)prodaja.Tepih.Length * (decimal)prodaja.Tepih.Width) / 10000m) * prodaja.Quantity)) - (((decimal)prodaja.Rabat / 100) * ((prodaja.Price * ((((decimal)prodaja.Tepih.Length * (decimal)prodaja.Tepih.Width) / 10000m) * prodaja.Quantity)))) : prodaja.Price * ((((decimal)prodaja.Tepih.Length * (decimal)prodaja.Tepih.Width) / 10000m) * prodaja.Quantity)
                            : prodaja.Rabat != null || prodaja.Rabat > 0 ? (prodaja.Price * prodaja.Quantity) - (((decimal)prodaja.Rabat / 100) * (prodaja.Price * prodaja.Quantity)) : prodaja.Price * prodaja.Quantity
                        ),
                    Info = g.Key.Prodavac
                });

            var paymentItems = payments.Select(p => new BuyerActivityItem
            {
                ActivityTime = p.PaymentTime,
                Type = "Payment",
                Amount = p.Amount,
                Info = p.PaymentType ?? "N/A"
            });

            var debtItems = debts.Select(p => new BuyerActivityItem
            {
                ActivityTime = p.DebtTime,
                Type = "Debt",
                Amount = p.DebtAmount,
                Info = "N/A",
                Disabled = false
            });

            IEnumerable<BuyerActivityItem> pastGroupedSales;
            IEnumerable<BuyerActivityItem> pastPaymentItems;
            IEnumerable<BuyerActivityItem> pastDebtItems;

            if (startDate.HasValue)
            {
                pastGroupedSales = pastSales
                    .GroupBy(p => new { p.VrijemeProdaje, p.Prodavac, p.Disabled })
                    .Select(g => new BuyerActivityItem
                    {
                        ActivityTime = g.Key.VrijemeProdaje,
                        Type = "Sale",
                        Amount = g.Sum(prodaja =>
                            prodaja.Tepih.PerM2
                                ? prodaja.Rabat != null || prodaja.Rabat > 0 ? (prodaja.Price * ((((decimal)prodaja.Tepih.Length * (decimal)prodaja.Tepih.Width) / 10000m) * prodaja.Quantity)) - (((decimal)prodaja.Rabat / 100) * ((prodaja.Price * ((((decimal)prodaja.Tepih.Length * (decimal)prodaja.Tepih.Width) / 10000m) * prodaja.Quantity)))) : prodaja.Price * ((((decimal)prodaja.Tepih.Length * (decimal)prodaja.Tepih.Width) / 10000m) * prodaja.Quantity)
                                : prodaja.Rabat != null || prodaja.Rabat > 0 ? (prodaja.Price * prodaja.Quantity) - (((decimal)prodaja.Rabat / 100) * (prodaja.Price * prodaja.Quantity)) : prodaja.Price * prodaja.Quantity
                        ),
                        Info = g.Key.Prodavac,
                        Disabled = g.Key.Disabled
                    });

                pastPaymentItems = pastPayments.Select(p => new BuyerActivityItem
                {
                    ActivityTime = p.PaymentTime,
                    Type = "Payment",
                    Amount = p.Amount,
                    Info = p.PaymentType ?? "N/A",
                    Disabled = p.Disabled
                });

                pastDebtItems = pastDebts.Select(p => new BuyerActivityItem
                {
                    ActivityTime = p.DebtTime,
                    Type = "Debt",
                    Amount = p.DebtAmount,
                    Info = "N/A",
                    Disabled = false
                });
            }
            else
            {
                pastGroupedSales = groupedSales.Where(s => s.Disabled == true);
                pastPaymentItems = paymentItems.Where(s => s.Disabled == true);
                pastDebtItems = debtItems.Where(s => s.Disabled == true);//nije neophodno posto je Ienumerable svakako prazan
            }

            var activities = groupedSales
                .Concat(paymentItems)
                .Concat(debtItems)
                .OrderBy(a => a.ActivityTime)
                .ToList();

            var salesUndisabled = groupedSales.Where(s => s.Disabled != true);
            var paymentsUndisabled = paymentItems.Where(s => s.Disabled != true);

            //NOVO
            var pastTotalSales = pastGroupedSales.Sum(s => s.Amount);
            var pastTotalPayments = pastPaymentItems.Sum(p => p.Amount);
            var pastTotalDugovanja = pastDebtItems.Sum(p => p.Amount);
            var pastTotalDebt = pastTotalSales + pastTotalDugovanja - pastTotalPayments;

            var totalSalesUndisabled = salesUndisabled.Sum(s => s.Amount);
            var totalPaymentsUndisabled = paymentsUndisabled.Sum(p => p.Amount);
            var totalDugovanjaUndisabled = debtItems.Sum(p => p.Amount);
            var totalDebtUndisabled = totalSalesUndisabled + totalDugovanjaUndisabled - totalPaymentsUndisabled;

            var totalDebt = totalDebtUndisabled + pastTotalDebt;

            // Generate PDF with iText7
            using var stream = new MemoryStream();
            using var writer = new PdfWriter(stream);
            using var pdf = new PdfDocument(writer);
            var document = new Document(pdf);

            string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
            if (!System.IO.File.Exists(fontPath))
            {
                _logger.LogError("Font file missing at {Path}", fontPath);
                return StatusCode(500, "Font file not found.");
            }

            PdfFont font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
            document.SetFont(font);
            ExportPrintDateHelper.AddPdfHeader(pdf, font);

            //var boldFont = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
            //var normalFont = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);

            var header = new Paragraph(buyer.CustomerFullName)
                .SimulateBold()
                //.SetFont(boldFont)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetFontSize(16);
            document.Add(header);

            if (startDate.HasValue && endDate.HasValue)
            {
                var dateInfo = new Paragraph($"Period: {startDate:dd.MM.yyyy} - {endDate:dd.MM.yyyy}")
                    .SetTextAlignment(TextAlignment.RIGHT)
                    .SetFontSize(10);
                document.Add(dateInfo);
            }

            decimal runningDebt = 0;
            int rowsPerPage = 30;
            int totalRows = activities.Count;
            int pageIndex = 0;

            for (int i = 0; i < totalRows; i += rowsPerPage)
            {
                var pageActivities = activities.Skip(i).Take(rowsPerPage).ToList();

                if (pageIndex > 0)
                {
                    // Force new page for clean layout
                    document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
                }

                var table = new Table(5).UseAllAvailableWidth();
                table.AddHeaderCell("#").SetBackgroundColor(ColorConstants.CYAN);
                table.AddHeaderCell(@Inventar.Resources.Resource.Time).SetBackgroundColor(ColorConstants.CYAN);
                table.AddHeaderCell(@Inventar.Resources.Resource.Type).SetBackgroundColor(ColorConstants.CYAN);
                table.AddHeaderCell(@Inventar.Resources.Resource.Amount).SetBackgroundColor(ColorConstants.CYAN);
                table.AddHeaderCell(@Inventar.Resources.Resource.SellerPaymentType).SetBackgroundColor(ColorConstants.CYAN);

                table.AddCell(new Cell().Add(new Paragraph("")).SetBackgroundColor(ColorConstants.PINK));
                table.AddCell(new Cell().Add(new Paragraph("")).SetBackgroundColor(ColorConstants.PINK));
                table.AddCell(new Cell().Add(new Paragraph(@Inventar.Resources.Resource.PreviousDebt)).SetBackgroundColor(ColorConstants.PINK));
                table.AddCell(new Cell().Add(new Paragraph($"{DecimalPrecision.Format(pastTotalDebt)}€")).SetBackgroundColor(ColorConstants.PINK));
                table.AddCell(new Cell().Add(new Paragraph("")).SetBackgroundColor(ColorConstants.PINK));

                if (pageIndex > 0)
                {
                    table.AddCell(new Cell().Add(new Paragraph("")).SetBackgroundColor(ColorConstants.YELLOW));
                    table.AddCell(new Cell().Add(new Paragraph("")).SetBackgroundColor(ColorConstants.YELLOW));
                    table.AddCell(new Cell().Add(new Paragraph(@Inventar.Resources.Resource.DebtSoFar)).SetBackgroundColor(ColorConstants.YELLOW));
                    table.AddCell(new Cell().Add(new Paragraph($"{DecimalPrecision.Format(runningDebt)}€")).SetBackgroundColor(ColorConstants.YELLOW));
                    table.AddCell(new Cell().Add(new Paragraph("")).SetBackgroundColor(ColorConstants.YELLOW));
                }

                int rowCounter = i + 1; // to match global row count
                foreach (var item in pageActivities)
                {
                    runningDebt += item.Type == "Sale" ? item.Amount : -item.Amount;

                    //var bgColor = item.Type == "Kupovina" ? ColorConstants.LIGHT_GRAY : ColorConstants.WHITE;
                    var bgColor = item.Type == "Sale" ? ColorConstants.LIGHT_GRAY : item.Type == "Payment" ? ColorConstants.GREEN : ColorConstants.WHITE;


                    table.AddCell(new Cell().Add(new Paragraph(rowCounter.ToString())).SetBackgroundColor(bgColor));
                    table.AddCell(new Cell().Add(new Paragraph(item.ActivityTime.ToString("dd-MM-yyyy HH:mm"))).SetBackgroundColor(bgColor));
                    table.AddCell(new Cell().Add(new Paragraph(item.Type)).SetBackgroundColor(bgColor));
                    table.AddCell(new Cell().Add(new Paragraph($"{DecimalPrecision.Format(item.Amount)}€")).SetBackgroundColor(bgColor));
                    table.AddCell(new Cell().Add(new Paragraph(item.Info)).SetBackgroundColor(bgColor));

                    rowCounter++;
                }

                document.Add(table);
                pageIndex++;
            }

            var totalParagraph = new Paragraph($"{@Inventar.Resources.Resource.Debt}: {DecimalPrecision.Format(totalDebtUndisabled)}€ | {@Inventar.Resources.Resource.PreviousDebt}: {DecimalPrecision.Format(pastTotalDebt/*totalDebtDisabled*/)}€ | {@Inventar.Resources.Resource.TotalDebt}: {DecimalPrecision.Format(totalDebt)}€")
                .SimulateBold()
                //.SetFont(boldFont)
                .SetFontSize(12)
                .SetTextAlignment(TextAlignment.RIGHT)
                .SetMarginTop(20);
            document.Add(totalParagraph);
            document.Close();

            return File(stream.ToArray(), "application/pdf", $"Aktivnost_kupca_{buyer.CustomerFullName}_{DateTime.Now:yyyyMMddHHmm}.pdf");
        }

        [HttpPost]
        public IActionResult GenerateBuysPDF([FromBody] BuysPdfRequest request)
        {
            if (request == null)
            {
                _logger.LogError("GenerateBuysPDF:  missing data or headers {req}", request);
                return BadRequest("Error occured while requesting data!");
            }

            using var ms = new MemoryStream();
            try
            {
                PdfWriter writer = new PdfWriter(ms);
                PdfDocument pdf = new PdfDocument(writer);
                Document document = new Document(pdf, PageSize.A4.Rotate());
                document.SetMargins(20, 20, 20, 20);

                // Load font with error check
                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font file missing at {Path}", fontPath);
                    return StatusCode(500, "Font file not found.");
                }

                PdfFont font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font).SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                // Add heading centered at the top
                var heading = new Paragraph(request.Heading ?? "")
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(10);
                document.Add(heading);

                // Determine number of columns safely
                int numColumns = (request.Data?.Count > 0) ? request.Data[0].Length - 1 : (request.ColumnHeaders?.Count ?? 0);
                if (numColumns == 0)
                    return BadRequest("No columns available to create the table.");

                var table = new Table(numColumns).UseAllAvailableWidth();

                // Add header row (column names)
                if (request.ColumnHeaders != null)
                {
                    foreach (var header in request.ColumnHeaders)
                    {
                        table.AddHeaderCell(new Cell()
                            .Add(new Paragraph(header ?? ""))
                            .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                            .SetTextAlignment(TextAlignment.CENTER)
                            .SimulateBold());
                    }
                }

                // Add filters row
                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = "";

                    if (request.Filters != null && request.Filters.TryGetValue(i, out string filterText))
                        filterValue = filterText;

                    if (i == 1 &&
                        !string.IsNullOrEmpty(request.MinDate) &&
                        !string.IsNullOrEmpty(request.MaxDate) &&
                        DateTime.TryParse(request.MinDate, out var minDate) &&
                        DateTime.TryParse(request.MaxDate, out var maxDate))
                    {
                        filterValue = $"{minDate:dd-MM-yyyy} - {maxDate:dd-MM-yyyy}";
                    }

                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                if (request.Data != null)
                {
                    AddPdfDataRows(
                        table,
                        request.Data,
                        numColumns,
                        request.RowQuantityPerM2Values,
                        request.RowQuantityPerUnitValues,
                        FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                        columnHeaders: request.ColumnHeaders);
                }

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders.Take(numColumns).ToArray(),
                    numColumns,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice);

                document.Add(table);
                document.Close();

                // Return PDF file
                return File(ms.ToArray(), "application/pdf", "Kupovine.pdf");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate Buys PDF");
                return StatusCode(500, "Internal server error while generating PDF.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> GenerateDetailsPDF([FromBody] DetailsPdfRequest request)
        {
            try
            {
                if (request == null || request.ColumnHeaders == null || request.Data == null || request.Filters == null)
                {
                    _logger.LogError("GenerateDetailsPDF:  missing data or headers {req}", request);
                    return BadRequest("Invalid request data.");
                }

                int numCols = request.ColumnHeaders.Count;
                if (numCols == 0 || request.Filters.Count != numCols)
                {
                    _logger.LogError("GenerateDetailsPDF: No columns provided {cols}.",numCols);
                    return BadRequest("Column headers and filters count mismatch.");
                }

                var headingRight = BuildDetailsExportHeadingRight(request);

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4.Rotate());
                document.SetMargins(20, 20, 20, 20);

                // Font setup
                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font file missing at {Path}", fontPath);
                    return StatusCode(500, "Missing font file.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font).SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                // Header: Left and Right aligned titles
                var headerTable = new Table(new float[] { 1, 1 }).UseAllAvailableWidth().SetBorder(Border.NO_BORDER);

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph(request.HeadingLeft ?? "").SimulateBold())
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.LEFT));

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph(headingRight))
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.RIGHT));

                document.Add(headerTable);
                document.Add(new Paragraph("\n"));

                var table = new Table(numCols).UseAllAvailableWidth();

                var headerBg = ColorConstants.LIGHT_GRAY;
                var filterBg = new DeviceRgb(255, 255, 200);
                var totalsBg = new DeviceRgb(220, 220, 220);

                // Column Headers
                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header ?? "").SimulateBold())
                        .SetBackgroundColor(headerBg)
                        .SetTextAlignment(TextAlignment.CENTER));
                }

                // Filter Headers
                foreach (var filter in request.Filters)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filter ?? ""))
                        .SetBackgroundColor(filterBg)
                        .SetTextAlignment(TextAlignment.CENTER));
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numCols,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                    FindZeroValueOrangeRedColumnIndexes(request.ColumnHeaders),
                    request.ColumnHeaders);

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders,
                    numCols,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice,
                    colorZeroMonetaryValues: true);

                document.Add(table);

                if (request.IncludeProductNumberSummaryTable)
                {
                    AddPdfProductNumberSummaryTable(
                        document,
                        request.ColumnHeaders,
                        request.Data,
                        request.RowQuantityPerM2Values,
                        request.RowQuantityPerUnitValues);
                }

                document.Close();

                var fileName = await BuildSaleExportFileNameAsync(
                    request.BuyerName,
                    request.SaleTime,
                    request.RowWarehouseValues,
                    "Detaljno",
                    "pdf",
                    request.IsSeparatedSale);

                return File(ms.ToArray(), "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating detailed PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public async Task<IActionResult> GenerateDetailsExcel([FromBody] DetailsPdfRequest request)
        {
            try
            {
                if (request == null || request.ColumnHeaders == null || request.Data == null || request.Filters == null)
                {
                    _logger.LogError("GenerateDetailsExcel: missing data or headers {req}", request);
                    return BadRequest("Invalid request data.");
                }

                int numCols = request.ColumnHeaders.Count;
                if (numCols == 0 || request.Filters.Count != numCols)
                {
                    _logger.LogError("GenerateDetailsExcel: No columns provided {cols}.", numCols);
                    return BadRequest("Column headers and filters count mismatch.");
                }

                var headingRight = BuildDetailsExportHeadingRight(request);

                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(@Inventar.Resources.Resource.Sales);
                worksheet.Style.Font.FontSize = 13;
                const int quantityColumnNumber = 11;
                const int m2TotalColumnNumber = 12;
                const int rabatColumnNumber = 13;
                var sourceDiscountedPriceColumnIndex = FindExportColumnIndex(
                    request.ColumnHeaders,
                    "€ - %",
                    Inventar.Resources.Resource.DiscountedPrice,
                    Inventar.Resources.Resource.PriceWithRabat);
                var discountedPriceColumnNumber = sourceDiscountedPriceColumnIndex >= 0 ? 14 : (int?)null;
                var totalPriceColumnNumber = discountedPriceColumnNumber.HasValue ? 15 : 14;
                var visibleLastColumnNumber = totalPriceColumnNumber;
                var helperColumnNumber = visibleLastColumnNumber + 1;
                var helperColumnLetter = XLHelper.GetColumnLetterFromNumber(helperColumnNumber);

                worksheet.Range(1, 1, 1, visibleLastColumnNumber).Merge().Value = request.HeadingLeft ?? string.Empty;
                StyleSimpleExportHeading(worksheet.Range(1, 1, 1, visibleLastColumnNumber));
                worksheet.Range(1, 1, 1, visibleLastColumnNumber).Style.Font.FontSize = 18;

                worksheet.Range(2, 1, 2, visibleLastColumnNumber).Merge().Value = headingRight;
                StyleSimpleExportSubheading(worksheet.Range(2, 1, 2, visibleLastColumnNumber));

                var headerRow = 4;
                worksheet.Cell(headerRow, 1).Value = "#";
                worksheet.Cell(headerRow, 2).Value = Inventar.Resources.Resource.ProductNumber;
                worksheet.Cell(headerRow, 3).Value = Inventar.Resources.Resource.Name;
                worksheet.Cell(headerRow, 4).Value = Inventar.Resources.Resource.Price;
                worksheet.Cell(headerRow, 5).Value = "Model";
                worksheet.Cell(headerRow, 6).Value = Inventar.Resources.Resource.Color;
                worksheet.Range(headerRow, 7, headerRow, 9).Merge().Value = Inventar.Resources.Resource.Size;
                worksheet.Cell(headerRow, 10).Value = "m²";
                worksheet.Cell(headerRow, 11).Value = Inventar.Resources.Resource.Quantity;
                worksheet.Cell(headerRow, 12).Value = Inventar.Resources.Resource.M2Total;
                worksheet.Cell(headerRow, rabatColumnNumber).Value = "Rabat %";
                if (discountedPriceColumnNumber.HasValue)
                {
                    worksheet.Cell(headerRow, discountedPriceColumnNumber.Value).Value = "€ - %";
                }
                worksheet.Cell(headerRow, totalPriceColumnNumber).Value = Inventar.Resources.Resource.TotalPrice;
                StyleSimpleExportRow(worksheet.Range(headerRow, 1, headerRow, visibleLastColumnNumber), XLColor.LightGray, true);

                var sourceNumberColumnIndex = FindExportColumnIndex(request.ColumnHeaders, "#");
                var sourceProductNumberColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.ProductNumber);
                var sourceNameColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.Name);
                var sourceModelColumnIndex = FindExportColumnIndex(request.ColumnHeaders, "Model");
                var sourceColorColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.Color);
                var sourceSizeColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.Size);
                var sourceQuantityColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.Quantity, Inventar.Resources.Resource.TotalQuantity);
                var sourceRabatColumnIndex = FindExportColumnIndex(request.ColumnHeaders, "Rabat %");
                var sourcePriceColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.Price);

                var hasFilters = request.Filters.Any(filterValue => !string.IsNullOrWhiteSpace(filterValue));
                var dataStartRow = hasFilters ? headerRow + 2 : headerRow + 1;
                if (hasFilters)
                {
                    var filterRow = headerRow + 1;
                    worksheet.Cell(filterRow, 1).Value = sourceNumberColumnIndex >= 0 ? request.Filters[sourceNumberColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Cell(filterRow, 2).Value = sourceProductNumberColumnIndex >= 0 ? request.Filters[sourceProductNumberColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Cell(filterRow, 3).Value = sourceNameColumnIndex >= 0 ? request.Filters[sourceNameColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Cell(filterRow, 4).Value = sourcePriceColumnIndex >= 0 ? request.Filters[sourcePriceColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Cell(filterRow, 5).Value = sourceModelColumnIndex >= 0 ? request.Filters[sourceModelColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Cell(filterRow, 6).Value = sourceColorColumnIndex >= 0 ? request.Filters[sourceColorColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Range(filterRow, 7, filterRow, 9).Merge().Value = sourceSizeColumnIndex >= 0 ? request.Filters[sourceSizeColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Cell(filterRow, 11).Value = sourceQuantityColumnIndex >= 0 ? request.Filters[sourceQuantityColumnIndex] ?? string.Empty : string.Empty;
                    worksheet.Cell(filterRow, rabatColumnNumber).Value = sourceRabatColumnIndex >= 0 ? request.Filters[sourceRabatColumnIndex] ?? string.Empty : string.Empty;
                    if (discountedPriceColumnNumber.HasValue)
                    {
                        worksheet.Cell(filterRow, discountedPriceColumnNumber.Value).Value =
                            request.Filters[sourceDiscountedPriceColumnIndex] ?? string.Empty;
                    }
                    StyleSimpleExportRow(worksheet.Range(filterRow, 1, filterRow, visibleLastColumnNumber), XLColor.FromHtml("#FFF2CC"));
                }

                var quantityPerM2Rows = new List<int>();
                var quantityPerUnitRows = new List<int>();
                var currentRow = dataStartRow;
                var orderedDataRowIndexes = Enumerable.Range(0, request.Data.Count)
                    // Keep the current order within each category, with per-unit products last.
                    .OrderBy(rowIndex => IsM2LikeDetailsExportRow(request, rowIndex) ? 0 : 1)
                    .ThenBy(rowIndex => rowIndex)
                    .ToList();

                foreach (var rowIndex in orderedDataRowIndexes)
                {
                    var sourceRow = request.Data[rowIndex];
                    var rowIsPerM2 = IsPerM2OnlyRow(request.RowQuantityPerM2Values, request.RowQuantityPerUnitValues, rowIndex);
                    var rowNumberText = sourceNumberColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceNumberColumnIndex) ?? string.Empty : (rowIndex + 1).ToString(CultureInfo.InvariantCulture);
                    var productNumberText = sourceProductNumberColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceProductNumberColumnIndex) ?? string.Empty : string.Empty;
                    var nameText = sourceNameColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceNameColumnIndex) ?? string.Empty : string.Empty;
                    var modelText = sourceModelColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceModelColumnIndex) ?? string.Empty : string.Empty;
                    var colorText = sourceColorColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceColorColumnIndex) ?? string.Empty : string.Empty;
                    var sizeText = sourceSizeColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceSizeColumnIndex) ?? string.Empty : string.Empty;
                    var rabatText = sourceRabatColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceRabatColumnIndex) ?? string.Empty : string.Empty;
                    var priceText = sourcePriceColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourcePriceColumnIndex) ?? string.Empty : string.Empty;
                    var quantityText = sourceQuantityColumnIndex >= 0 ? sourceRow.ElementAtOrDefault(sourceQuantityColumnIndex) ?? string.Empty : string.Empty;
                    var (widthValue, lengthValue) = ParseExcelSizeParts(sizeText);
                    var priceValue = TryParseExcelDecimal(priceText);
                    var rabatValue = TryParseExcelDecimal(rabatText);

                    worksheet.Cell(currentRow, 1).Value = rowNumberText;
                    worksheet.Cell(currentRow, 2).Value = productNumberText;
                    worksheet.Cell(currentRow, 3).Value = nameText;
                    worksheet.Cell(currentRow, 5).Value = modelText;
                    worksheet.Cell(currentRow, 6).Value = colorText;
                    worksheet.Cell(currentRow, 8).Value = widthValue.HasValue || lengthValue.HasValue ? "X" : string.Empty;
                    var rowIsPoMjeri = request.RowPoMjeriValues?.ElementAtOrDefault(rowIndex) == true;
                    worksheet.Cell(currentRow, helperColumnNumber).Value = rowIsPoMjeri
                        ? "PM"
                        : rowIsPerM2 ? "M" : string.Empty;

                    if (priceValue.HasValue)
                    {
                        worksheet.Cell(currentRow, 4).Value = priceValue.Value;
                        worksheet.Cell(currentRow, 4).Style.NumberFormat.Format = "0.00\"€\"";
                    }

                    if (widthValue.HasValue)
                    {
                        worksheet.Cell(currentRow, 7).Value = widthValue.Value;
                        worksheet.Cell(currentRow, 7).Style.NumberFormat.Format = "0";
                    }

                    if (lengthValue.HasValue)
                    {
                        worksheet.Cell(currentRow, 9).Value = lengthValue.Value;
                        worksheet.Cell(currentRow, 9).Style.NumberFormat.Format = "0";
                    }

                    if (TryParseExcelInteger(quantityText) is { } quantityValue)
                    {
                        worksheet.Cell(currentRow, quantityColumnNumber).Value = quantityValue;
                        worksheet.Cell(currentRow, quantityColumnNumber).Style.NumberFormat.Format = "0";

                        if (rowIsPerM2)
                        {
                            worksheet.Cell(currentRow, quantityColumnNumber).Style.Font.FontColor = PerM2QuantityExcelColor;
                            quantityPerM2Rows.Add(currentRow);
                        }
                        else
                        {
                            quantityPerUnitRows.Add(currentRow);
                        }
                    }

                    if (rabatValue.HasValue)
                    {
                        worksheet.Cell(currentRow, rabatColumnNumber).Value = rabatValue.Value;
                        worksheet.Cell(currentRow, rabatColumnNumber).Style.NumberFormat.Format = "0.00";
                    }

                    worksheet.Cell(currentRow, 10).FormulaA1 = $"=IF(OR({helperColumnLetter}{currentRow}=\"M\",{helperColumnLetter}{currentRow}=\"PM\"),IF(OR(G{currentRow}=\"\",I{currentRow}=\"\"),\"\",ROUND(G{currentRow}*I{currentRow}/10000,2)),\"\")";
                    worksheet.Cell(currentRow, 10).Style.NumberFormat.Format = "0.00";
                    worksheet.Cell(currentRow, 12).FormulaA1 = $"=IF(OR({helperColumnLetter}{currentRow}=\"M\",{helperColumnLetter}{currentRow}=\"PM\"),IF(J{currentRow}=\"\",\"\",ROUND(J{currentRow}*K{currentRow},2)),\"\")";
                    worksheet.Cell(currentRow, 12).Style.NumberFormat.Format = "0.00";
                    if (discountedPriceColumnNumber.HasValue)
                    {
                        worksheet.Cell(currentRow, discountedPriceColumnNumber.Value).FormulaA1 =
                            $"=ROUND(D{currentRow}*(1-IF(M{currentRow}=\"\",0,M{currentRow})/100),2)";
                        worksheet.Cell(currentRow, discountedPriceColumnNumber.Value).Style.NumberFormat.Format = "0.00\"€\"";
                        worksheet.Cell(currentRow, discountedPriceColumnNumber.Value).Style.Font.Bold = true;
                    }
                    worksheet.Cell(currentRow, totalPriceColumnNumber).FormulaA1 = $"=ROUND(ROUND(IF({helperColumnLetter}{currentRow}=\"M\",D{currentRow}*L{currentRow},IF({helperColumnLetter}{currentRow}=\"PM\",D{currentRow}*MAX(I{currentRow},100)/100*K{currentRow},D{currentRow}*K{currentRow})),2)*(1-IF(M{currentRow}=\"\",0,M{currentRow})/100),2)";
                    worksheet.Cell(currentRow, totalPriceColumnNumber).Style.NumberFormat.Format = "0.00\"€\"";

                    for (var columnNumber = 1; columnNumber <= visibleLastColumnNumber; columnNumber++)
                    {
                        worksheet.Cell(currentRow, columnNumber).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        worksheet.Cell(currentRow, columnNumber).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                        worksheet.Cell(currentRow, columnNumber).Style.Alignment.WrapText = true;
                    }

                    currentRow++;
                }

                var dataEndRow = currentRow - 1;
                var totalsPerM2Row = dataEndRow + 1;
                var totalsPerUnitRow = totalsPerM2Row + 1;
                var totalsRow = totalsPerUnitRow + 1;

                void StyleDetailsTotalsRow(int rowNumber, XLColor backgroundColor)
                {
                    StyleSimpleExportRow(worksheet.Range(rowNumber, 1, rowNumber, visibleLastColumnNumber), backgroundColor, true);
                }

                worksheet.Range(totalsPerM2Row, 1, totalsPerM2Row, 10).Merge().Value = $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerM2})";
                worksheet.Cell(totalsPerM2Row, quantityColumnNumber).FormulaA1 = BuildExcelSumFormulaForSpecificRows(quantityColumnNumber, quantityPerM2Rows);
                worksheet.Cell(totalsPerM2Row, quantityColumnNumber).Style.NumberFormat.Format = "0";
                StyleDetailsTotalsRow(totalsPerM2Row, XLColor.FromHtml("#F2F2F2"));
                worksheet.Cell(totalsPerM2Row, quantityColumnNumber).Style.Font.FontColor = PerM2QuantityExcelColor;

                worksheet.Range(totalsPerUnitRow, 1, totalsPerUnitRow, 10).Merge().Value = $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerUnit})";
                worksheet.Cell(totalsPerUnitRow, quantityColumnNumber).FormulaA1 = BuildExcelSumFormulaForSpecificRows(quantityColumnNumber, quantityPerUnitRows);
                worksheet.Cell(totalsPerUnitRow, quantityColumnNumber).Style.NumberFormat.Format = "0";
                StyleDetailsTotalsRow(totalsPerUnitRow, XLColor.FromHtml("#F2F2F2"));

                worksheet.Range(totalsRow, 1, totalsRow, 10).Merge().Value = $"{Inventar.Resources.Resource.Total}:";
                worksheet.Cell(totalsRow, quantityColumnNumber).FormulaA1 = $"=SUM(K{totalsPerM2Row}:K{totalsPerUnitRow})";
                worksheet.Cell(totalsRow, quantityColumnNumber).Style.NumberFormat.Format = "0";
                worksheet.Cell(totalsRow, m2TotalColumnNumber).FormulaA1 = BuildExcelSumFormulaForRange(m2TotalColumnNumber, dataStartRow, dataEndRow);
                worksheet.Cell(totalsRow, m2TotalColumnNumber).Style.NumberFormat.Format = "0.00";
                worksheet.Cell(totalsRow, totalPriceColumnNumber).FormulaA1 = BuildExcelSumFormulaForRange(totalPriceColumnNumber, dataStartRow, dataEndRow);
                worksheet.Cell(totalsRow, totalPriceColumnNumber).Style.NumberFormat.Format = "0.00\"€\"";
                StyleDetailsTotalsRow(totalsRow, XLColor.FromHtml("#D9EAD3"));

                ApplyZeroMonetaryConditionalFormat(worksheet.Range(dataStartRow, 4, dataEndRow, 4));
                if (discountedPriceColumnNumber.HasValue)
                {
                    ApplyZeroMonetaryConditionalFormat(
                        worksheet.Range(dataStartRow, discountedPriceColumnNumber.Value, dataEndRow, discountedPriceColumnNumber.Value));
                }
                ApplyZeroMonetaryConditionalFormat(worksheet.Range(dataStartRow, totalPriceColumnNumber, totalsRow, totalPriceColumnNumber));

                var productNumberSummaryRows = BuildProductNumberSummaryRows(
                    request.ColumnHeaders,
                    request.Data,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    m2First: true);
                var lastUsedRow = AddLinkedExcelProductNumberSummaryTable(
                    worksheet,
                    totalsRow + 2,
                    dataStartRow,
                    dataEndRow,
                    productNumberColumnNumber: 2,
                    quantityColumnNumber,
                    m2TotalColumnNumber,
                    helperColumnNumber,
                    visibleLastColumnNumber,
                    productNumberSummaryRows,
                    summaryStartColumn: 4) - 1;

                worksheet.Range(headerRow, 1, totalsRow, visibleLastColumnNumber).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                worksheet.Range(headerRow, 1, totalsRow, visibleLastColumnNumber).Style.Border.InsideBorder = XLBorderStyleValues.Thin;

                worksheet.SheetView.FreezeRows(hasFilters ? headerRow + 1 : headerRow);
                worksheet.PageSetup.SetRowsToRepeatAtTop(1, hasFilters ? headerRow + 1 : headerRow);
                worksheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
                worksheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
                ApplyNarrowExcelMargins(worksheet.PageSetup);
                worksheet.PageSetup.PagesWide = 1;
                worksheet.PageSetup.PrintAreas.Add($"A1:{XLHelper.GetColumnLetterFromNumber(visibleLastColumnNumber)}{lastUsedRow}");

                worksheet.Column(1).Width = 5;
                worksheet.Column(2).Width = 15;
                worksheet.Column(3).Width = 24;
                worksheet.Column(4).Width = 10;
                worksheet.Column(5).Width = 14;
                worksheet.Column(6).Width = 14;
                worksheet.Column(7).Width = 8;
                worksheet.Column(8).Width = 4;
                worksheet.Column(9).Width = 8;
                worksheet.Column(10).Width = 9;
                worksheet.Column(11).Width = 10;
                worksheet.Column(12).Width = 11;
                worksheet.Column(rabatColumnNumber).Width = 9;
                if (discountedPriceColumnNumber.HasValue)
                {
                    worksheet.Column(discountedPriceColumnNumber.Value).Width = 10;
                }
                worksheet.Column(totalPriceColumnNumber).Width = 12;
                worksheet.Column(helperColumnNumber).Hide();
                // Keep the customer heading prominent while the table remains compact.
                worksheet.Range(2, 1, totalsRow, visibleLastColumnNumber).Style.Font.FontSize = 13;
                worksheet.Range(1, 1, 1, visibleLastColumnNumber).Style.Font.FontSize = 18;
                worksheet.Rows(1, lastUsedRow).AdjustToContents();

                using var stream = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook, preserveConfiguredMinimumWidths: false);
                worksheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
                workbook.SaveAs(stream);
                var fileName = await BuildSaleExportFileNameAsync(
                    request.BuyerName,
                    request.SaleTime,
                    request.RowWarehouseValues,
                    "Detaljno",
                    "xlsx",
                    request.IsSeparatedSale);

                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating detailed Excel.");
                return StatusCode(500, "An error occurred while generating the Excel file.");
            }
        }

        [HttpPost]
        public IActionResult GenerateAllSalesPDF([FromBody] AllSalesPdfRequest request)
        {
            try
            {
                if (request == null || request.Data == null || request.Data.Count == 0 || request.ColumnHeaders == null)
                {
                    _logger.LogError("GenerateAllSalesPDF:  missing data or headers {req}", request);
                    return BadRequest("Invalid request: missing data or column headers.");
                }

                int numColumns = request.ColumnHeaders.Count;

                if (numColumns == 0)
                {
                    _logger.LogError("GenerateAllSalesPDF: No columns provided.");
                    return BadRequest("No columns provided.");
                }

                var saleTimeColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.SaleTime);
                var priceColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.Price);
                var totalPriceColumnIndex = FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalPrice);
                float[] columnWidths = new float[numColumns];
                for (int i = 0; i < numColumns; i++)
                {
                    columnWidths[i] = (i == 1 || i == 4 || i == numColumns - 1) ? 3f : (i == 6 /*|| i == numColumns - 1*/) ? 2.5f : (i == 0 || i == 2 || i == 3) ? 1.0f : 1.4f;

                    if (i == saleTimeColumnIndex)
                    {
                        columnWidths[i] = 2f;
                    }
                    else if (i == priceColumnIndex || i == totalPriceColumnIndex)
                    {
                        columnWidths[i] = 2.1f;
                    }
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4.Rotate());
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font not found at path: {FontPath}", fontPath);
                    return StatusCode(500, "Font file is missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font).SetFontSize(8);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                AddPdfExportHeading(document, request.Heading, request.FilterSummary, 14, 15);

                var table = new Table(UnitValue.CreatePercentArray(columnWidths)).UseAllAvailableWidth();

                // Header
                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SimulateBold()
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SetPadding(5));
                }

                // Filters
                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = "";

                    if (i == 1 && DateTime.TryParse(request.MinDate, out var minDate) && DateTime.TryParse(request.MaxDate, out var maxDate))
                        filterValue = $"{minDate:dd-MM-yyyy} - {maxDate:dd-MM-yyyy}";
                    else if (request.Filters?.TryGetValue(i, out var val) == true)
                        filterValue = val;

                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SetPadding(5));
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numColumns,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                    FindZeroValueOrangeRedColumnIndexes(request.ColumnHeaders),
                    request.ColumnHeaders);

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders,
                    numColumns,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice,
                    colorZeroMonetaryValues: true);

                document.Add(table);

                if (request.IncludeProductNumberSummaryTable)
                {
                    AddPdfProductNumberSummaryTable(
                        document,
                        request.ColumnHeaders,
                        request.Data,
                        request.RowQuantityPerM2Values,
                        request.RowQuantityPerUnitValues);
                }

                document.Close();

                return File(ms.ToArray(), "application/pdf", "Prodaje.pdf");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating AllSales PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GenerateSalesPDF([FromBody] BuysPdfRequest request)
        {
            try
            {
                if (request == null || request.Data == null || request.Data.Count == 0 || request.ColumnHeaders == null)
                {
                    _logger.LogError("GenerateSalesPDF:  missing data or headers {req}", request);
                    return BadRequest("Invalid request: missing data or column headers.");
                }

                int numColumns = request.Data[0].Length - 1;
                if (numColumns <= 0 || request.ColumnHeaders.Count < numColumns)
                {
                    _logger.LogError("GenerateSalesPDF: Column header count mismatch or insufficient data: {numCols}.", numColumns);
                    return BadRequest("Column header count mismatch or insufficient data.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4.Rotate());
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font not found at path: {FontPath}", fontPath);
                    return StatusCode(500, "Font file is missing.");
                }

                PdfFont font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                // Heading
                document.Add(new Paragraph(request.Heading ?? "")
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(10));

                var table = new Table(numColumns).UseAllAvailableWidth();

                // Column Headers
                foreach (var header in request.ColumnHeaders.Take(numColumns))
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                // Filters row
                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";

                    if (i == 1 && DateTime.TryParse(request.MinDate, out var minDate) && DateTime.TryParse(request.MaxDate, out var maxDate))
                    {
                        filterValue = $"{minDate:dd-MM-yyyy} - {maxDate:dd-MM-yyyy}";
                    }

                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numColumns,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                    FindZeroValueOrangeRedColumnIndexes(request.ColumnHeaders.Take(numColumns).ToArray()),
                    request.ColumnHeaders.Take(numColumns).ToArray());

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders.Take(numColumns).ToArray(),
                    numColumns,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice,
                    colorZeroMonetaryValues: true);

                document.Add(table);
                AddPdfProductNumberSummaryTable(
                    document,
                    request.ColumnHeaders.Take(numColumns).ToArray(),
                    request.Data,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues);
                document.Close();

                return File(ms.ToArray(), "application/pdf", "Grupisane_prodaje.pdf");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating sales PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GenerateSalesExcel([FromBody] BuysPdfRequest request)
        {
            try
            {
                if (request == null || request.Data == null || request.Data.Count == 0 || request.ColumnHeaders == null)
                {
                    _logger.LogError("GenerateSalesExcel: missing data or headers {req}", request);
                    return BadRequest("Invalid request: missing data or column headers.");
                }

                int numColumns = request.Data[0].Length - 1;
                if (numColumns <= 0 || request.ColumnHeaders.Count < numColumns)
                {
                    _logger.LogError("GenerateSalesExcel: Column header count mismatch or insufficient data: {numCols}.", numColumns);
                    return BadRequest("Column header count mismatch or insufficient data.");
                }

                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(@Inventar.Resources.Resource.SalesGrouped);

                worksheet.Range(1, 1, 1, numColumns).Merge().Value = request.Heading ?? string.Empty;
                StyleSimpleExportHeading(worksheet.Range(1, 1, 1, numColumns));

                var headerRow = 3;
                for (int columnIndex = 0; columnIndex < numColumns; columnIndex++)
                {
                    worksheet.Cell(headerRow, columnIndex + 1).Value = request.ColumnHeaders[columnIndex] ?? string.Empty;
                }
                StyleSimpleExportRow(worksheet.Range(headerRow, 1, headerRow, numColumns), XLColor.LightGray, true);

                var filterRow = headerRow + 1;
                for (int columnIndex = 0; columnIndex < numColumns; columnIndex++)
                {
                    var filterValue = request.Filters?.GetValueOrDefault(columnIndex) ?? string.Empty;
                    if (columnIndex == 1)
                    {
                        filterValue = FormatDateRange(request.MinDate, request.MaxDate, filterValue);
                    }

                    worksheet.Cell(filterRow, columnIndex + 1).Value = filterValue;
                }
                StyleSimpleExportRow(worksheet.Range(filterRow, 1, filterRow, numColumns), XLColor.FromHtml("#FFF2CC"));

                var currentRow = filterRow + 1;
                PopulateSimpleExportDataRows(
                    worksheet,
                    currentRow,
                    numColumns,
                    request.ColumnHeaders.Take(numColumns).ToArray(),
                    request.Data,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindZeroValueOrangeRedColumnIndexes(request.ColumnHeaders.Take(numColumns).ToArray()));

                currentRow += request.Data.Count;
                currentRow = AddSimpleExportSplitTotalsRows(
                    worksheet,
                    currentRow,
                    numColumns,
                    request.ColumnHeaders.Take(numColumns).ToArray(),
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice,
                    filterRow + 1,
                    request.Data.Count,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    useSumFormulas: true,
                    colorZeroMonetaryValues: true);

                currentRow = AddExcelProductNumberSummaryTable(
                    worksheet,
                    currentRow + 1,
                    request.ColumnHeaders.Take(numColumns).ToArray(),
                    request.Data,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    numColumns);

                FinalizeSimpleExportWorksheet(worksheet, currentRow - 1, numColumns);

                using var stream = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook);
                workbook.SaveAs(stream);
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    "Grupisane_prodaje.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating sales Excel.");
                return StatusCode(500, "An error occurred while generating the Excel file.");
            }
        }

        private static string FormatDateRange(string? minDate, string? maxDate, string fallback = "")
        {
            var hasMin = DateTime.TryParse(minDate, out var parsedMin);
            var hasMax = DateTime.TryParse(maxDate, out var parsedMax);

            if (hasMin && hasMax)
            {
                return $"{parsedMin:dd-MM-yyyy} - {parsedMax:dd-MM-yyyy}";
            }

            if (hasMin)
            {
                return $"{parsedMin:dd-MM-yyyy} -";
            }

            if (hasMax)
            {
                return $"- {parsedMax:dd-MM-yyyy}";
            }

            return fallback;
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

        private static (decimal? Width, decimal? Length) ParseExcelSizeParts(string? sizeValue)
        {
            if (string.IsNullOrWhiteSpace(sizeValue))
            {
                return (null, null);
            }

            var normalized = sizeValue.Trim().Replace('x', 'X');
            foreach (var separator in new[] { " X ", "X" })
            {
                var parts = normalized.Split(separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2)
                {
                    return (TryParseExcelDecimal(parts[0]), TryParseExcelDecimal(parts[1]));
                }
            }

            return (null, null);
        }

        private static void StyleSimpleExportHeading(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Font.FontSize = 14;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            range.Style.Fill.BackgroundColor = XLColor.LightGray;
            range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        }

        private static void StyleSimpleExportSubheading(IXLRange range)
        {
            range.Style.Font.Bold = true;
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        private static void AddPdfExportHeading(
            Document document,
            string? title,
            string? filterSummary,
            float titleFontSize,
            float marginBottom)
        {
            if (string.IsNullOrWhiteSpace(filterSummary))
            {
                document.Add(new Paragraph(title ?? string.Empty)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(titleFontSize)
                    .SetMarginBottom(marginBottom));
                return;
            }

            var headingTable = new Table(UnitValue.CreatePercentArray(new[] { 0.25f, 0.5f, 0.25f }))
                .UseAllAvailableWidth()
                .SetMarginBottom(marginBottom);

            headingTable.AddCell(new Cell()
                .SetBorder(Border.NO_BORDER)
                .SetPadding(0));
            headingTable.AddCell(new Cell()
                .SetBorder(Border.NO_BORDER)
                .SetPadding(0)
                .Add(new Paragraph(title ?? string.Empty)
                    .SimulateBold()
                    .SetFontSize(titleFontSize)
                    .SetTextAlignment(TextAlignment.CENTER)));
            headingTable.AddCell(new Cell()
                .SetBorder(Border.NO_BORDER)
                .SetPadding(0)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .Add(new Paragraph(filterSummary)
                    .SetFontSize(9)
                    .SetTextAlignment(TextAlignment.RIGHT)));

            document.Add(headingTable);
        }

        private static void ApplyNarrowExcelMargins(IXLPageSetup pageSetup)
        {
            pageSetup.Margins.Left = 0.25;
            pageSetup.Margins.Right = 0.25;
            pageSetup.Margins.Top = 0.75;
            pageSetup.Margins.Bottom = 0.75;
            pageSetup.Margins.Header = 0.3;
            pageSetup.Margins.Footer = 0.3;
        }

        private static void StyleSimpleExportRow(IXLRange range, XLColor backgroundColor, bool bold = false)
        {
            range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            range.Style.Alignment.WrapText = true;
            range.Style.Fill.BackgroundColor = backgroundColor;
            range.Style.Font.Bold = bold;
            range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        }

        private static void ApplyZeroMonetaryConditionalFormat(IXLRange range)
        {
            range.AddConditionalFormat()
                .WhenEquals(0)
                .Font.SetFontColor(ZeroMonetaryExcelColor);
        }

        private static void FinalizeSimpleExportWorksheet(IXLWorksheet worksheet, int lastRow, int lastColumn)
        {
            worksheet.SheetView.FreezeRows(4);
            worksheet.Columns(1, lastColumn).AdjustToContents();
            worksheet.Rows(1, lastRow).AdjustToContents();
        }

        private static readonly DeviceRgb PerM2QuantityPdfColor = new(0, 128, 0);
        private static readonly DeviceRgb ZeroMonetaryPdfColor = new(255, 69, 0);
        private static readonly DeviceRgb PdfSubtotalRowColor = new(242, 242, 242);
        private static readonly DeviceRgb PdfGrandTotalRowColor = new(217, 234, 211);
        private static readonly XLColor PerM2QuantityExcelColor = XLColor.FromHtml("#008000");
        private static readonly XLColor ZeroMonetaryExcelColor = XLColor.FromHtml("#FF4500");
        private static readonly DeviceRgb ProductNumberSummaryYellowPdfColor = new(255, 242, 204);
        private static readonly DeviceRgb ProductNumberSummaryGreenPdfColor = new(217, 234, 211);
        private static readonly DeviceRgb ProductNumberSummaryBluePdfColor = new(207, 226, 243);
        private static readonly DeviceRgb ProductNumberSummaryTotalPdfColor = new(244, 204, 204);
        private static readonly XLColor ProductNumberSummaryYellowExcelColor = XLColor.FromHtml("#FFF2CC");
        private static readonly XLColor ProductNumberSummaryGreenExcelColor = XLColor.FromHtml("#D9EAD3");
        private static readonly XLColor ProductNumberSummaryBlueExcelColor = XLColor.FromHtml("#CFE2F3");
        private static readonly XLColor ProductNumberSummaryTotalExcelColor = XLColor.FromHtml("#F4CCCC");

        private static string NormalizeExportHeader(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            foreach (var character in value.Trim().ToUpperInvariant())
            {
                if (char.IsWhiteSpace(character) || character is ':' or '.' or '(' or ')' or '-' or '_' or '/')
                {
                    continue;
                }

                builder.Append(character switch
                {
                    '²' => '2',
                    _ => character
                });
            }

            return builder.ToString();
        }

        private static bool IsMatchingExportHeader(string? header, params string[] candidates)
        {
            var normalizedHeader = NormalizeExportHeader(header);
            if (string.IsNullOrEmpty(normalizedHeader))
            {
                return false;
            }

            foreach (var candidate in candidates)
            {
                if (normalizedHeader == NormalizeExportHeader(candidate))
                {
                    return true;
                }
            }

            return false;
        }

        private static int FindExportColumnIndex(IReadOnlyList<string>? headers, params string[] candidates)
        {
            if (headers == null)
            {
                return -1;
            }

            for (var index = 0; index < headers.Count; index++)
            {
                if (IsMatchingExportHeader(headers[index], candidates))
                {
                    return index;
                }
            }

            return -1;
        }

        private static HashSet<int> FindZeroValueOrangeRedColumnIndexes(IReadOnlyList<string>? headers)
        {
            var indexes = new HashSet<int>();
            if (headers == null)
            {
                return indexes;
            }

            for (var index = 0; index < headers.Count; index++)
            {
                if (IsMatchingExportHeader(
                    headers[index],
                    Inventar.Resources.Resource.Price,
                    Inventar.Resources.Resource.TotalPrice,
                    "€ - %"))
                {
                    indexes.Add(index);
                }
            }

            return indexes;
        }

        private static HashSet<int> FindDiscountedPriceColumnIndexes(IReadOnlyList<string>? headers)
        {
            var indexes = new HashSet<int>();
            if (headers == null)
            {
                return indexes;
            }

            for (var index = 0; index < headers.Count; index++)
            {
                if (IsMatchingExportHeader(
                    headers[index],
                    "€ - %",
                    Inventar.Resources.Resource.DiscountedPrice,
                    Inventar.Resources.Resource.PriceWithRabat))
                {
                    indexes.Add(index);
                }
            }

            return indexes;
        }

        private static bool IsPerM2OnlyRow(IReadOnlyList<int>? rowQuantityPerM2Values, IReadOnlyList<int>? rowQuantityPerUnitValues, int rowIndex)
        {
            var perM2Value = rowQuantityPerM2Values != null && rowIndex < rowQuantityPerM2Values.Count
                ? rowQuantityPerM2Values[rowIndex]
                : 0;
            var perUnitValue = rowQuantityPerUnitValues != null && rowIndex < rowQuantityPerUnitValues.Count
                ? rowQuantityPerUnitValues[rowIndex]
                : 0;

            return perM2Value > 0 && perUnitValue == 0;
        }

        private static bool IsM2LikeDetailsExportRow(DetailsPdfRequest request, int rowIndex)
        {
            return request.RowPoMjeriValues?.ElementAtOrDefault(rowIndex) == true ||
                IsPerM2OnlyRow(request.RowQuantityPerM2Values, request.RowQuantityPerUnitValues, rowIndex);
        }

        private static Cell CreatePdfExportCell(
            string? text,
            bool bold = false,
            Color? backgroundColor = null,
            Color? fontColor = null,
            int rowSpan = 1,
            int colSpan = 1)
        {
            var paragraph = new Paragraph(text ?? string.Empty)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetMultipliedLeading(1.15f);

            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            var cell = new Cell(rowSpan, colSpan)
                .Add(paragraph)
                .SetTextAlignment(TextAlignment.CENTER)
                .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                .SetPadding(5);

            if (bold)
            {
                cell.SimulateBold();
            }

            if (backgroundColor != null)
            {
                cell.SetBackgroundColor(backgroundColor);
            }

            return cell;
        }

        private static void AddPdfDataRows(
            Table table,
            IReadOnlyList<string[]> rows,
            int numColumns,
            IReadOnlyList<int>? rowQuantityPerM2Values,
            IReadOnlyList<int>? rowQuantityPerUnitValues,
            int quantityColumnIndex,
            IReadOnlySet<int>? zeroValueOrangeRedColumnIndexes = null,
            IReadOnlyList<string>? columnHeaders = null)
        {
            var discountedPriceColumnIndexes = FindDiscountedPriceColumnIndexes(columnHeaders);

            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                var row = rows[rowIndex];
                var perM2OnlyRow = quantityColumnIndex >= 0 && IsPerM2OnlyRow(rowQuantityPerM2Values, rowQuantityPerUnitValues, rowIndex);
                var hasQuantityMetadata = (rowQuantityPerM2Values?.Count ?? 0) > rowIndex ||
                    (rowQuantityPerUnitValues?.Count ?? 0) > rowIndex;
                var rowQuantity = (rowQuantityPerM2Values?.ElementAtOrDefault(rowIndex) ?? 0) +
                    (rowQuantityPerUnitValues?.ElementAtOrDefault(rowIndex) ?? 0);

                for (var columnIndex = 0; columnIndex < numColumns; columnIndex++)
                {
                    var value = row.ElementAtOrDefault(columnIndex) ?? string.Empty;
                    if (columnIndex == quantityColumnIndex && string.IsNullOrWhiteSpace(value) && hasQuantityMetadata)
                    {
                        // The browser's DataTables representation can omit a cell's display value.
                        // The per-row quantity split is sent separately and remains authoritative.
                        value = rowQuantity.ToString(CultureInfo.InvariantCulture);
                    }

                    Color? fontColor = null;
                    if (zeroValueOrangeRedColumnIndexes?.Contains(columnIndex) == true &&
                        TryParseExcelDecimal(value) == 0m)
                    {
                        fontColor = ZeroMonetaryPdfColor;
                    }
                    else if (perM2OnlyRow && columnIndex == quantityColumnIndex)
                    {
                        fontColor = PerM2QuantityPdfColor;
                    }

                    table.AddCell(CreatePdfExportCell(
                        value,
                        bold: discountedPriceColumnIndexes.Contains(columnIndex),
                        fontColor: fontColor));
                }
            }
        }

        private static void AddPdfSummaryRow(
            Table table,
            int numColumns,
            string label,
            Dictionary<int, string> valuesByColumn,
            Color backgroundColor,
            Dictionary<int, Color>? valueColors = null)
        {
            if (valuesByColumn.Count == 0)
            {
                table.AddCell(CreatePdfExportCell(label, bold: true, backgroundColor: backgroundColor, colSpan: numColumns));
                return;
            }

            var firstValueColumn = valuesByColumn.Keys.Min();
            if (firstValueColumn > 0)
            {
                table.AddCell(CreatePdfExportCell(label, bold: true, backgroundColor: backgroundColor, colSpan: firstValueColumn));
            }

            for (var columnIndex = firstValueColumn; columnIndex < numColumns; columnIndex++)
            {
                valuesByColumn.TryGetValue(columnIndex, out var value);
                Color? fontColor = null;
                if (valueColors != null)
                {
                    valueColors.TryGetValue(columnIndex, out fontColor);
                }

                table.AddCell(CreatePdfExportCell(value ?? string.Empty, bold: true, backgroundColor: backgroundColor, fontColor: fontColor));
            }
        }

        private void AddPdfSplitTotalsRows(
            Table table,
            IReadOnlyList<string> headers,
            int numColumns,
            int totalQuantityPerM2,
            int totalQuantityPerUnit,
            decimal? totalM2 = null,
            decimal? totalPrice = null,
            bool colorZeroMonetaryValues = false)
        {
            var quantityColumnIndex = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalQuantity,
                Inventar.Resources.Resource.Quantity);

            if (quantityColumnIndex < 0)
            {
                quantityColumnIndex = numColumns - 1;
            }

            AddPdfSummaryRow(
                    table,
                    numColumns,
                    $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerM2})",
                    new Dictionary<int, string>
                    {
                        [quantityColumnIndex] = totalQuantityPerM2.ToString(CultureInfo.InvariantCulture)
                    },
                    PdfSubtotalRowColor,
                    new Dictionary<int, Color>
                    {
                        [quantityColumnIndex] = PerM2QuantityPdfColor
                });

            AddPdfSummaryRow(
                    table,
                    numColumns,
                    $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerUnit})",
                    new Dictionary<int, string>
                    {
                        [quantityColumnIndex] = totalQuantityPerUnit.ToString(CultureInfo.InvariantCulture)
                    },
                PdfSubtotalRowColor);

            var overallValues = new Dictionary<int, string>
            {
                [quantityColumnIndex] = (totalQuantityPerM2 + totalQuantityPerUnit).ToString(CultureInfo.InvariantCulture)
            };

            var m2ColumnIndex = FindExportColumnIndex(headers, Inventar.Resources.Resource.M2Total);
            if (m2ColumnIndex >= 0 && totalM2.HasValue)
            {
                overallValues[m2ColumnIndex] = totalM2.Value.ToString("0.00", CultureInfo.InvariantCulture);
            }

            var priceColumnIndex = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalPrice,
                Inventar.Resources.Resource.Amount);
            if (priceColumnIndex < 0)
            {
                priceColumnIndex = FindExportColumnIndex(headers, Inventar.Resources.Resource.Price);
            }
            if (priceColumnIndex >= 0 && totalPrice.HasValue)
            {
                overallValues[priceColumnIndex] = $"{DecimalPrecision.Format(totalPrice.Value)}€";
            }

            var overallValueColors = new Dictionary<int, Color>();
            if (colorZeroMonetaryValues && priceColumnIndex >= 0 && totalPrice == 0m)
            {
                overallValueColors[priceColumnIndex] = ZeroMonetaryPdfColor;
            }

            AddPdfSummaryRow(
                table,
                numColumns,
                $"{Inventar.Resources.Resource.Total}:",
                overallValues,
                PdfGrandTotalRowColor,
                overallValueColors.Count > 0 ? overallValueColors : null);
        }

        private void AddPdfPerDayTotalsRow(
            Table table,
            IReadOnlyList<string> headers,
            int numColumns,
            int totalQuantityPerUnit,
            decimal totalM2,
            decimal totalSpent,
            Color? backgroundColor = null)
        {
            var quantityColumnIndex = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalQuantity,
                Inventar.Resources.Resource.Quantity);
            var m2ColumnIndex = FindExportColumnIndex(headers, Inventar.Resources.Resource.M2Total);
            var totalSpentColumnIndex = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalSpent,
                Inventar.Resources.Resource.TotalPrice,
                Inventar.Resources.Resource.Price,
                Inventar.Resources.Resource.Amount);

            var valuesByColumn = new Dictionary<int, string>();
            if (totalSpentColumnIndex >= 0)
            {
                valuesByColumn[totalSpentColumnIndex] = $"{DecimalPrecision.Format(totalSpent)} €";
            }
            if (m2ColumnIndex >= 0)
            {
                valuesByColumn[m2ColumnIndex] = $"{DecimalPrecision.Format(totalM2)} m²";
            }
            if (quantityColumnIndex >= 0)
            {
                valuesByColumn[quantityColumnIndex] = totalQuantityPerUnit.ToString(CultureInfo.InvariantCulture);
            }

            AddPdfSummaryRow(
                table,
                numColumns,
                Inventar.Resources.Resource.Total,
                valuesByColumn,
                backgroundColor ?? PdfGrandTotalRowColor);
        }

        private void AddPdfWarehouseGroupedInventoryTotals(
            Table table,
            int numColumns,
            int totalQuantityPerM2,
            int totalQuantityPerUnit,
            decimal? totalM2,
            bool includeUnitTotals,
            bool includeM2Totals)
        {
            var quantityColumnIndex = Math.Max(0, numColumns - 1);

            if (includeM2Totals)
            {
                AddPdfSummaryRow(
                    table,
                    numColumns,
                    $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerM2})",
                    new Dictionary<int, string>
                    {
                        [quantityColumnIndex] = totalQuantityPerM2.ToString(CultureInfo.InvariantCulture)
                    },
                    PdfSubtotalRowColor,
                    new Dictionary<int, Color>
                    {
                        [quantityColumnIndex] = PerM2QuantityPdfColor
                    });
            }

            if (includeUnitTotals)
            {
                AddPdfSummaryRow(
                    table,
                    numColumns,
                    $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerUnit})",
                    new Dictionary<int, string>
                    {
                        [quantityColumnIndex] = totalQuantityPerUnit.ToString(CultureInfo.InvariantCulture)
                    },
                    PdfSubtotalRowColor);
            }

            if (includeM2Totals && totalM2.HasValue)
            {
                AddPdfSummaryRow(
                    table,
                    numColumns,
                    Inventar.Resources.Resource.M2Total,
                    new Dictionary<int, string>
                    {
                        [quantityColumnIndex] = $"{totalM2.Value.ToString("0.00", CultureInfo.InvariantCulture)} m²"
                    },
                    PdfGrandTotalRowColor,
                    new Dictionary<int, Color>
                    {
                        [quantityColumnIndex] = PerM2QuantityPdfColor
                    });
            }
        }

        private static void WriteSimpleExportCellValue(IXLCell cell, string? headerText, string? rawValue)
        {
            var value = rawValue ?? string.Empty;

            if (IsMatchingExportHeader(headerText, Inventar.Resources.Resource.M2Total, "M2") &&
                TryParseExcelDecimal(value) is { } m2Value)
            {
                cell.Value = m2Value;
                cell.Style.NumberFormat.Format = "0.00";
                return;
            }

            if (IsMatchingExportHeader(
                    headerText,
                    Inventar.Resources.Resource.TotalSpent,
                    Inventar.Resources.Resource.TotalPrice,
                    Inventar.Resources.Resource.Price,
                    Inventar.Resources.Resource.Amount) &&
                TryParseExcelDecimal(value) is { } priceValue)
            {
                cell.Value = priceValue;
                cell.Style.NumberFormat.Format = "0.00\"€\"";
                return;
            }

            if (IsMatchingExportHeader(headerText, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity) &&
                TryParseExcelInteger(value) is { } quantityValue)
            {
                cell.Value = quantityValue;
                cell.Style.NumberFormat.Format = "0";
                return;
            }

            cell.Value = value;
        }

        private static void PopulateSimpleExportDataRows(
            IXLWorksheet worksheet,
            int startRow,
            int numColumns,
            IReadOnlyList<string> headers,
            IReadOnlyList<string[]> rows,
            IReadOnlyList<int>? rowQuantityPerM2Values,
            IReadOnlyList<int>? rowQuantityPerUnitValues,
            IReadOnlySet<int>? zeroValueOrangeRedColumnIndexes = null)
        {
            var quantityColumnIndex = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalQuantity,
                Inventar.Resources.Resource.Quantity);
            var discountedPriceColumnIndexes = FindDiscountedPriceColumnIndexes(headers);

            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                var currentRow = startRow + rowIndex;
                var row = rows[rowIndex];

                for (var columnIndex = 0; columnIndex < numColumns; columnIndex++)
                {
                    WriteSimpleExportCellValue(
                        worksheet.Cell(currentRow, columnIndex + 1),
                        headers.ElementAtOrDefault(columnIndex),
                        row.ElementAtOrDefault(columnIndex));
                    if (discountedPriceColumnIndexes.Contains(columnIndex))
                    {
                        worksheet.Cell(currentRow, columnIndex + 1).Style.Font.Bold = true;
                    }
                }

                StyleSimpleExportRow(worksheet.Range(currentRow, 1, currentRow, numColumns), XLColor.White);

                if (quantityColumnIndex >= 0 && IsPerM2OnlyRow(rowQuantityPerM2Values, rowQuantityPerUnitValues, rowIndex))
                {
                    worksheet.Cell(currentRow, quantityColumnIndex + 1).Style.Font.FontColor = PerM2QuantityExcelColor;
                }
            }

            if (zeroValueOrangeRedColumnIndexes != null && rows.Count > 0)
            {
                foreach (var columnIndex in zeroValueOrangeRedColumnIndexes)
                {
                    if (columnIndex >= 0 && columnIndex < numColumns)
                    {
                        ApplyZeroMonetaryConditionalFormat(
                            worksheet.Range(startRow, columnIndex + 1, startRow + rows.Count - 1, columnIndex + 1));
                    }
                }
            }
        }

        private static int AddSimpleExportSummaryRow(
            IXLWorksheet worksheet,
            int rowNumber,
            int numColumns,
            string label,
            Dictionary<int, Action<IXLCell>> valueWriters,
            XLColor backgroundColor,
            Dictionary<int, XLColor>? valueColors = null)
        {
            var firstValueColumn = valueWriters.Count > 0 ? valueWriters.Keys.Min() : numColumns;
            firstValueColumn = Math.Max(2, firstValueColumn);

            worksheet.Range(rowNumber, 1, rowNumber, firstValueColumn - 1).Merge().Value = label;

            for (var columnNumber = firstValueColumn; columnNumber <= numColumns; columnNumber++)
            {
                if (valueWriters.TryGetValue(columnNumber, out var writer))
                {
                    writer(worksheet.Cell(rowNumber, columnNumber));
                }
                else
                {
                    worksheet.Cell(rowNumber, columnNumber).Value = string.Empty;
                }
            }

            StyleSimpleExportRow(worksheet.Range(rowNumber, 1, rowNumber, numColumns), backgroundColor, true);

            if (valueColors != null)
            {
                foreach (var (columnNumber, color) in valueColors)
                {
                    worksheet.Cell(rowNumber, columnNumber).Style.Font.FontColor = color;
                }
            }

            return rowNumber + 1;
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

        private static string GetCountResourceLabel()
        {
            return Inventar.Resources.Resource.ResourceManager.GetString("Count", CultureInfo.CurrentUICulture) ?? "Count";
        }

        private sealed class ProductNumberSummaryRow
        {
            public ProductNumberSummaryRow(string productNumber)
            {
                ProductNumber = productNumber;
            }

            public string ProductNumber { get; }
            public int Quantity { get; set; }
            public bool HasQuantity { get; set; }
            public decimal M2Total { get; set; }
            public bool HasM2Total { get; set; }
        }

        private static (
            string[] Headers,
            List<string[]> Rows,
            List<int> QuantityPerM2Values,
            List<int> QuantityPerUnitValues)
            BuildReceiptProductNumberSummaryData(IEnumerable<ReceiptWithSellerViewModel> receiptRows)
        {
            var headers = new[]
            {
                Inventar.Resources.Resource.ProductNumber,
                Inventar.Resources.Resource.Quantity,
                Inventar.Resources.Resource.M2Total
            };
            var rows = new List<string[]>();
            var quantityPerM2Values = new List<int>();
            var quantityPerUnitValues = new List<int>();

            foreach (var receiptRow in receiptRows)
            {
                var isM2Like = QuantitySplitHelper.IsM2Like(receiptRow.PerM2, receiptRow.PoMjeri)
                    || receiptRow.M2PerUnit.HasValue;

                rows.Add(new[]
                {
                    receiptRow.ProductNumber ?? string.Empty,
                    receiptRow.Quantity.ToString(CultureInfo.InvariantCulture),
                    DecimalPrecision.FormatOrEmpty(receiptRow.M2Total)
                });
                quantityPerM2Values.Add(isM2Like ? receiptRow.Quantity : 0);
                quantityPerUnitValues.Add(isM2Like ? 0 : receiptRow.Quantity);
            }

            return (headers, rows, quantityPerM2Values, quantityPerUnitValues);
        }

        private static Color? GetPdfProductNumberSummaryCellColor(ProductNumberSummaryRow summaryRow, int columnIndex)
        {
            if (summaryRow.HasQuantity && summaryRow.HasM2Total)
            {
                return ProductNumberSummaryBluePdfColor;
            }

            return columnIndex switch
            {
                0 when summaryRow.HasQuantity => ProductNumberSummaryYellowPdfColor,
                1 when summaryRow.HasQuantity => ProductNumberSummaryYellowPdfColor,
                1 when summaryRow.HasM2Total => ProductNumberSummaryGreenPdfColor,
                2 when summaryRow.HasM2Total => ProductNumberSummaryGreenPdfColor,
                _ => null
            };
        }

        private static XLColor? GetExcelProductNumberSummaryCellColor(ProductNumberSummaryRow summaryRow, int columnIndex)
        {
            if (summaryRow.HasQuantity && summaryRow.HasM2Total)
            {
                return ProductNumberSummaryBlueExcelColor;
            }

            return columnIndex switch
            {
                0 when summaryRow.HasQuantity => ProductNumberSummaryYellowExcelColor,
                1 when summaryRow.HasQuantity => ProductNumberSummaryYellowExcelColor,
                1 when summaryRow.HasM2Total => ProductNumberSummaryGreenExcelColor,
                2 when summaryRow.HasM2Total => ProductNumberSummaryGreenExcelColor,
                _ => null
            };
        }

        private static int? GetRowSplitQuantity(IReadOnlyList<int>? values, int rowIndex)
        {
            if (values == null || rowIndex < 0 || rowIndex >= values.Count)
            {
                return null;
            }

            return values[rowIndex];
        }

        private static List<ProductNumberSummaryRow> BuildProductNumberSummaryRows(
            IReadOnlyList<string>? headers,
            IReadOnlyList<string[]>? rows,
            IReadOnlyList<int>? rowQuantityPerM2Values,
            IReadOnlyList<int>? rowQuantityPerUnitValues,
            bool m2First = false)
        {
            if (headers == null || rows == null || rows.Count == 0)
            {
                return [];
            }

            var productNumberColumnIndex = FindExportColumnIndex(headers, Inventar.Resources.Resource.ProductNumber);
            if (productNumberColumnIndex < 0)
            {
                return [];
            }

            var quantityColumnIndex = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalQuantity,
                Inventar.Resources.Resource.Quantity);
            var m2TotalColumnIndex = FindExportColumnIndex(
                headers,
                Inventar.Resources.Resource.M2Total,
                "m2 total",
                "m² total");

            var summariesByProductNumber = new Dictionary<string, ProductNumberSummaryRow>(StringComparer.CurrentCultureIgnoreCase);

            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                var row = rows[rowIndex];
                var productNumber = (row.ElementAtOrDefault(productNumberColumnIndex) ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(productNumber))
                {
                    continue;
                }

                if (!summariesByProductNumber.TryGetValue(productNumber, out var summaryRow))
                {
                    summaryRow = new ProductNumberSummaryRow(productNumber);
                    summariesByProductNumber[productNumber] = summaryRow;
                }

                var perM2Quantity = GetRowSplitQuantity(rowQuantityPerM2Values, rowIndex);
                var perUnitQuantity = GetRowSplitQuantity(rowQuantityPerUnitValues, rowIndex);

                var rawQuantity = quantityColumnIndex >= 0 ? row.ElementAtOrDefault(quantityColumnIndex) : null;
                var parsedQuantity = TryParseExcelInteger(rawQuantity);

                var rawM2Total = m2TotalColumnIndex >= 0 ? row.ElementAtOrDefault(m2TotalColumnIndex) : null;
                var parsedM2Total = TryParseExcelDecimal(rawM2Total);
                var rowLooksLikePerM2 = perM2Quantity.GetValueOrDefault() > 0 || !string.IsNullOrWhiteSpace(rawM2Total);

                if (perUnitQuantity.GetValueOrDefault() > 0)
                {
                    summaryRow.Quantity += perUnitQuantity.GetValueOrDefault();
                    summaryRow.HasQuantity = true;
                }
                else if (!rowLooksLikePerM2 && parsedQuantity.HasValue)
                {
                    summaryRow.Quantity += parsedQuantity.GetValueOrDefault();
                    summaryRow.HasQuantity = true;
                }

                if (perM2Quantity.GetValueOrDefault() > 0 || !string.IsNullOrWhiteSpace(rawM2Total))
                {
                    summaryRow.HasM2Total = true;
                    if (parsedM2Total.HasValue)
                    {
                        summaryRow.M2Total += parsedM2Total.GetValueOrDefault();
                    }
                }
            }

            if (m2First)
            {
                return summariesByProductNumber.Values
                    .OrderBy(item => item.HasM2Total ? 0 : 1)
                    .ThenBy(item => item.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }

            return summariesByProductNumber.Values
                .OrderBy(item => item.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static List<(string ProductNumber, int Count)> BuildProductNumberCountRows(
            IReadOnlyList<string>? headers,
            IReadOnlyList<string[]>? rows)
        {
            if (headers == null || rows == null || rows.Count == 0)
            {
                return [];
            }

            var productNumberColumnIndex = FindExportColumnIndex(headers, Inventar.Resources.Resource.ProductNumber);
            if (productNumberColumnIndex < 0)
            {
                return [];
            }

            return rows
                .Select(row => (row.ElementAtOrDefault(productNumberColumnIndex) ?? string.Empty).Trim())
                .Where(productNumber => !string.IsNullOrWhiteSpace(productNumber))
                .GroupBy(productNumber => productNumber, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => (
                    ProductNumber: group.OrderBy(productNumber => productNumber, StringComparer.CurrentCultureIgnoreCase).First(),
                    Count: group.Count()))
                .OrderBy(item => item.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private void AddPdfProductNumberSummaryTable(
            Document document,
            IReadOnlyList<string>? headers,
            IReadOnlyList<string[]>? rows,
            IReadOnlyList<int>? rowQuantityPerM2Values,
            IReadOnlyList<int>? rowQuantityPerUnitValues)
        {
            var summaryRows = BuildProductNumberSummaryRows(headers, rows, rowQuantityPerM2Values, rowQuantityPerUnitValues);
            if (summaryRows.Count == 0)
            {
                return;
            }

            document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));

            var summaryTable = new Table(UnitValue.CreatePercentArray(new float[] { 1.8f, 3.2f, 1.8f }))
                .UseAllAvailableWidth()
                .SetMarginTop(12);

            summaryTable.AddHeaderCell(CreatePdfExportCell(
                Inventar.Resources.Resource.Quantity,
                bold: true,
                backgroundColor: ColorConstants.LIGHT_GRAY));
            summaryTable.AddHeaderCell(CreatePdfExportCell(
                Inventar.Resources.Resource.ProductNumber,
                bold: true,
                backgroundColor: ColorConstants.LIGHT_GRAY));
            summaryTable.AddHeaderCell(CreatePdfExportCell(
                Inventar.Resources.Resource.M2Total,
                bold: true,
                backgroundColor: ColorConstants.LIGHT_GRAY));

            foreach (var summaryRow in summaryRows)
            {
                summaryTable.AddCell(CreatePdfExportCell(
                    summaryRow.HasQuantity
                        ? summaryRow.Quantity.ToString(CultureInfo.InvariantCulture)
                        : string.Empty,
                    backgroundColor: GetPdfProductNumberSummaryCellColor(summaryRow, 0)));
                summaryTable.AddCell(CreatePdfExportCell(
                    summaryRow.ProductNumber,
                    backgroundColor: GetPdfProductNumberSummaryCellColor(summaryRow, 1)));
                summaryTable.AddCell(CreatePdfExportCell(
                    summaryRow.HasM2Total
                        ? summaryRow.M2Total.ToString("0.00", CultureInfo.InvariantCulture)
                        : string.Empty,
                    backgroundColor: GetPdfProductNumberSummaryCellColor(summaryRow, 2)));
            }

            summaryTable.AddCell(CreatePdfExportCell(
                summaryRows.Sum(summaryRow => summaryRow.Quantity).ToString(CultureInfo.InvariantCulture),
                bold: true,
                backgroundColor: ProductNumberSummaryTotalPdfColor));
            summaryTable.AddCell(CreatePdfExportCell(
                Inventar.Resources.Resource.Total,
                bold: true,
                backgroundColor: ProductNumberSummaryTotalPdfColor));
            summaryTable.AddCell(CreatePdfExportCell(
                summaryRows.Sum(summaryRow => summaryRow.M2Total).ToString("0.00", CultureInfo.InvariantCulture),
                bold: true,
                backgroundColor: ProductNumberSummaryTotalPdfColor));

            document.Add(summaryTable);
        }

        private void AddPdfProductNumberCountTable(
            Document document,
            IReadOnlyList<string>? headers,
            IReadOnlyList<string[]>? rows)
        {
            var countRows = BuildProductNumberCountRows(headers, rows);
            if (countRows.Count == 0)
            {
                return;
            }

            var summaryTable = new Table(UnitValue.CreatePercentArray(new float[] { 4f, 1.5f }))
                .UseAllAvailableWidth()
                .SetMarginTop(12);

            summaryTable.AddHeaderCell(CreatePdfExportCell(
                Inventar.Resources.Resource.ProductNumber,
                bold: true,
                backgroundColor: ColorConstants.LIGHT_GRAY));
            summaryTable.AddHeaderCell(CreatePdfExportCell(
                GetCountResourceLabel(),
                bold: true,
                backgroundColor: ColorConstants.LIGHT_GRAY));

            foreach (var (productNumber, count) in countRows)
            {
                summaryTable.AddCell(CreatePdfExportCell(productNumber));
                summaryTable.AddCell(CreatePdfExportCell(count.ToString(CultureInfo.InvariantCulture)));
            }

            document.Add(summaryTable);
        }

        private static int AddLinkedExcelProductNumberSummaryTable(
            IXLWorksheet worksheet,
            int startRow,
            int dataStartRow,
            int dataEndRow,
            int productNumberColumnNumber,
            int quantityColumnNumber,
            int m2TotalColumnNumber,
            int helperColumnNumber,
            int centerWithinColumnCount,
            IReadOnlyList<ProductNumberSummaryRow> summaryRows,
            int? summaryStartColumn = null)
        {
            if (dataEndRow < dataStartRow || summaryRows.Count == 0)
            {
                return startRow;
            }

            const int summaryColumnCount = 3;
            var resolvedSummaryStartColumn = summaryStartColumn ?? Math.Max(
                1,
                (Math.Max(summaryColumnCount, centerWithinColumnCount) - summaryColumnCount) / 2 + 1);
            var summaryQuantityColumnNumber = resolvedSummaryStartColumn;
            var summaryProductNumberColumnNumber = resolvedSummaryStartColumn + 1;
            var summaryM2TotalColumnNumber = resolvedSummaryStartColumn + 2;
            var summaryQuantityColumn = XLHelper.GetColumnLetterFromNumber(summaryQuantityColumnNumber);
            var summaryProductNumberColumn = XLHelper.GetColumnLetterFromNumber(summaryProductNumberColumnNumber);
            var summaryM2TotalColumn = XLHelper.GetColumnLetterFromNumber(summaryM2TotalColumnNumber);
            var productNumberColumn = XLHelper.GetColumnLetterFromNumber(productNumberColumnNumber);
            var quantityColumn = XLHelper.GetColumnLetterFromNumber(quantityColumnNumber);
            var m2TotalColumn = XLHelper.GetColumnLetterFromNumber(m2TotalColumnNumber);
            var helperColumn = XLHelper.GetColumnLetterFromNumber(helperColumnNumber);
            var productNumberRange = $"${productNumberColumn}${dataStartRow}:${productNumberColumn}${dataEndRow}";
            var quantityRange = $"${quantityColumn}${dataStartRow}:${quantityColumn}${dataEndRow}";
            var m2TotalRange = $"${m2TotalColumn}${dataStartRow}:${m2TotalColumn}${dataEndRow}";
            var helperRange = $"${helperColumn}${dataStartRow}:${helperColumn}${dataEndRow}";
            var firstSummaryDataRow = startRow + 1;
            var sourceRowsByProductNumber = Enumerable
                .Range(dataStartRow, dataEndRow - dataStartRow + 1)
                .Select(rowNumber => new
                {
                    ProductNumber = worksheet.Cell(rowNumber, productNumberColumnNumber).GetString().Trim(),
                    RowNumber = rowNumber
                })
                .Where(item => !string.IsNullOrWhiteSpace(item.ProductNumber))
                .GroupBy(item => item.ProductNumber, StringComparer.CurrentCultureIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().RowNumber, StringComparer.CurrentCultureIgnoreCase);

            worksheet.PageSetup.AddHorizontalPageBreak(startRow - 2);
            worksheet.Cell(startRow, summaryQuantityColumnNumber).Value = Inventar.Resources.Resource.Quantity;
            worksheet.Cell(startRow, summaryProductNumberColumnNumber).Value = Inventar.Resources.Resource.ProductNumber;
            worksheet.Cell(startRow, summaryM2TotalColumnNumber).Value = Inventar.Resources.Resource.M2Total;
            StyleSimpleExportRow(
                worksheet.Range(startRow, resolvedSummaryStartColumn, startRow, summaryM2TotalColumnNumber),
                XLColor.LightGray,
                true);

            var currentRow = firstSummaryDataRow;
            foreach (var summaryRow in summaryRows)
            {
                // Reference a source cell directly. Unlike an array formula, this remains valid
                // when there is only one product row and does not cause Excel repair prompts.
                if (sourceRowsByProductNumber.TryGetValue(summaryRow.ProductNumber, out var sourceRowNumber))
                {
                    worksheet.Cell(currentRow, summaryProductNumberColumnNumber).FormulaA1 = $"=${productNumberColumn}${sourceRowNumber}";
                }
                else
                {
                    worksheet.Cell(currentRow, summaryProductNumberColumnNumber).Value = summaryRow.ProductNumber;
                }

                var summaryProductReference = $"{summaryProductNumberColumn}{currentRow}";
                worksheet.Cell(currentRow, summaryQuantityColumnNumber).FormulaA1 =
                    $"=IF(COUNTIFS({productNumberRange},{summaryProductReference},{helperRange},\"<>M\",{helperRange},\"<>PM\")=0,\"\",SUMIFS({quantityRange},{productNumberRange},{summaryProductReference},{helperRange},\"<>M\",{helperRange},\"<>PM\"))";
                worksheet.Cell(currentRow, summaryM2TotalColumnNumber).FormulaA1 =
                    $"=IF(COUNTIFS({productNumberRange},{summaryProductReference},{helperRange},\"M\")+COUNTIFS({productNumberRange},{summaryProductReference},{helperRange},\"PM\")=0,\"\",SUMIFS({m2TotalRange},{productNumberRange},{summaryProductReference},{helperRange},\"M\")+SUMIFS({m2TotalRange},{productNumberRange},{summaryProductReference},{helperRange},\"PM\"))";
                worksheet.Cell(currentRow, summaryQuantityColumnNumber).Style.NumberFormat.Format = "0";
                worksheet.Cell(currentRow, summaryM2TotalColumnNumber).Style.NumberFormat.Format = "0.00";
                StyleSimpleExportRow(
                    worksheet.Range(currentRow, resolvedSummaryStartColumn, currentRow, summaryM2TotalColumnNumber),
                    XLColor.White);

                for (var columnIndex = 0; columnIndex < 3; columnIndex++)
                {
                    var backgroundColor = GetExcelProductNumberSummaryCellColor(summaryRow, columnIndex);
                    if (backgroundColor != null)
                    {
                        worksheet.Cell(currentRow, resolvedSummaryStartColumn + columnIndex).Style.Fill.BackgroundColor = backgroundColor;
                    }
                }

                currentRow++;
            }

            worksheet.Cell(currentRow, summaryQuantityColumnNumber).FormulaA1 =
                BuildExcelSumFormulaForRange(summaryQuantityColumnNumber, firstSummaryDataRow, currentRow - 1);
            worksheet.Cell(currentRow, summaryQuantityColumnNumber).Style.NumberFormat.Format = "0";
            worksheet.Cell(currentRow, summaryProductNumberColumnNumber).Value = Inventar.Resources.Resource.Total;
            worksheet.Cell(currentRow, summaryM2TotalColumnNumber).FormulaA1 =
                BuildExcelSumFormulaForRange(summaryM2TotalColumnNumber, firstSummaryDataRow, currentRow - 1);
            worksheet.Cell(currentRow, summaryM2TotalColumnNumber).Style.NumberFormat.Format = "0.00";
            StyleSimpleExportRow(
                worksheet.Range(currentRow, resolvedSummaryStartColumn, currentRow, summaryM2TotalColumnNumber),
                ProductNumberSummaryTotalExcelColor,
                true);
            worksheet.Range(startRow, resolvedSummaryStartColumn, currentRow, summaryM2TotalColumnNumber)
                .Style.Font.FontSize = 18;

            return currentRow + 1;
        }

        private int AddExcelProductNumberSummaryTable(
            IXLWorksheet worksheet,
            int startRow,
            IReadOnlyList<string>? headers,
            IReadOnlyList<string[]>? rows,
            IReadOnlyList<int>? rowQuantityPerM2Values,
            IReadOnlyList<int>? rowQuantityPerUnitValues,
            int centerWithinColumnCount,
            bool startOnNewPage = true)
        {
            var summaryRows = BuildProductNumberSummaryRows(headers, rows, rowQuantityPerM2Values, rowQuantityPerUnitValues);
            if (summaryRows.Count == 0)
            {
                return startRow;
            }

            if (startOnNewPage)
            {
                worksheet.PageSetup.AddHorizontalPageBreak(startRow - 1);
            }

            const int summaryColumnCount = 3;
            var summaryStartColumn = Math.Max(1, (Math.Max(summaryColumnCount, centerWithinColumnCount) - summaryColumnCount) / 2 + 1);
            var summaryQuantityColumnNumber = summaryStartColumn;
            var summaryProductNumberColumnNumber = summaryStartColumn + 1;
            var summaryM2TotalColumnNumber = summaryStartColumn + 2;

            worksheet.Cell(startRow, summaryQuantityColumnNumber).Value = Inventar.Resources.Resource.Quantity;
            worksheet.Cell(startRow, summaryProductNumberColumnNumber).Value = Inventar.Resources.Resource.ProductNumber;
            worksheet.Cell(startRow, summaryM2TotalColumnNumber).Value = Inventar.Resources.Resource.M2Total;
            StyleSimpleExportRow(
                worksheet.Range(startRow, summaryStartColumn, startRow, summaryM2TotalColumnNumber),
                XLColor.LightGray,
                true);

            var currentRow = startRow + 1;
            foreach (var summaryRow in summaryRows)
            {
                if (summaryRow.HasQuantity)
                {
                    worksheet.Cell(currentRow, summaryQuantityColumnNumber).Value = summaryRow.Quantity;
                    worksheet.Cell(currentRow, summaryQuantityColumnNumber).Style.NumberFormat.Format = "0";
                }

                worksheet.Cell(currentRow, summaryProductNumberColumnNumber).Value = summaryRow.ProductNumber;

                if (summaryRow.HasM2Total)
                {
                    worksheet.Cell(currentRow, summaryM2TotalColumnNumber).Value = summaryRow.M2Total;
                    worksheet.Cell(currentRow, summaryM2TotalColumnNumber).Style.NumberFormat.Format = "0.00";
                }

                StyleSimpleExportRow(
                    worksheet.Range(currentRow, summaryStartColumn, currentRow, summaryM2TotalColumnNumber),
                    XLColor.White);

                for (var columnIndex = 0; columnIndex < 3; columnIndex++)
                {
                    var backgroundColor = GetExcelProductNumberSummaryCellColor(summaryRow, columnIndex);
                    if (backgroundColor != null)
                    {
                        worksheet.Cell(currentRow, summaryStartColumn + columnIndex).Style.Fill.BackgroundColor = backgroundColor;
                    }
                }

                currentRow++;
            }

            var firstSummaryDataRow = startRow + 1;
            worksheet.Cell(currentRow, summaryQuantityColumnNumber).FormulaA1 =
                BuildExcelSumFormulaForRange(summaryQuantityColumnNumber, firstSummaryDataRow, currentRow - 1);
            worksheet.Cell(currentRow, summaryQuantityColumnNumber).Style.NumberFormat.Format = "0";
            worksheet.Cell(currentRow, summaryProductNumberColumnNumber).Value = Inventar.Resources.Resource.Total;
            worksheet.Cell(currentRow, summaryM2TotalColumnNumber).FormulaA1 =
                BuildExcelSumFormulaForRange(summaryM2TotalColumnNumber, firstSummaryDataRow, currentRow - 1);
            worksheet.Cell(currentRow, summaryM2TotalColumnNumber).Style.NumberFormat.Format = "0.00";
            StyleSimpleExportRow(
                worksheet.Range(currentRow, summaryStartColumn, currentRow, summaryM2TotalColumnNumber),
                ProductNumberSummaryTotalExcelColor,
                true);
            worksheet.Range(startRow, summaryStartColumn, currentRow, summaryM2TotalColumnNumber)
                .Style.Font.FontSize = 15;

            currentRow++;

            return currentRow;
        }

        private int AddExcelProductNumberCountTable(
            IXLWorksheet worksheet,
            int startRow,
            IReadOnlyList<string>? headers,
            IReadOnlyList<string[]>? rows)
        {
            var countRows = BuildProductNumberCountRows(headers, rows);
            if (countRows.Count == 0)
            {
                return startRow;
            }

            worksheet.Cell(startRow, 1).Value = Inventar.Resources.Resource.ProductNumber;
            worksheet.Cell(startRow, 2).Value = GetCountResourceLabel();
            StyleSimpleExportRow(worksheet.Range(startRow, 1, startRow, 2), XLColor.LightGray, true);

            var currentRow = startRow + 1;
            foreach (var (productNumber, count) in countRows)
            {
                worksheet.Cell(currentRow, 1).Value = productNumber;
                worksheet.Cell(currentRow, 2).Value = count;
                worksheet.Cell(currentRow, 2).Style.NumberFormat.Format = "0";
                StyleSimpleExportRow(worksheet.Range(currentRow, 1, currentRow, 2), XLColor.White);
                currentRow++;
            }

            return currentRow;
        }

        private int AddSimpleExportSplitTotalsRows(
            IXLWorksheet worksheet,
            int startRow,
            int numColumns,
            IReadOnlyList<string> headers,
            int totalQuantityPerM2,
            int totalQuantityPerUnit,
            decimal? totalM2 = null,
            decimal? totalPrice = null,
            int dataStartRow = 0,
            int dataRowCount = 0,
            IReadOnlyList<int>? rowQuantityPerM2Values = null,
            IReadOnlyList<int>? rowQuantityPerUnitValues = null,
            bool useSumFormulas = false,
            bool colorZeroMonetaryValues = false)
        {
            var quantityColumnNumber = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalQuantity,
                Inventar.Resources.Resource.Quantity) + 1;

            if (quantityColumnNumber <= 0)
            {
                quantityColumnNumber = numColumns;
            }

            var currentRow = startRow;
            var dataEndRow = dataRowCount > 0 ? dataStartRow + dataRowCount - 1 : 0;
            var perM2SummaryRowNumber = currentRow;

            currentRow = AddSimpleExportSummaryRow(
                worksheet,
                currentRow,
                numColumns,
                $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerM2})",
                new Dictionary<int, Action<IXLCell>>
                {
                    [quantityColumnNumber] = cell =>
                    {
                        if (useSumFormulas)
                        {
                            var perM2Rows = Enumerable.Range(0, dataRowCount)
                                .Where(index => rowQuantityPerM2Values != null &&
                                    index < rowQuantityPerM2Values.Count &&
                                    rowQuantityPerM2Values[index] > 0)
                                .Select(index => dataStartRow + index);

                            cell.FormulaA1 = BuildExcelSumFormulaForSpecificRows(quantityColumnNumber, perM2Rows);
                        }
                        else
                        {
                            cell.Value = totalQuantityPerM2;
                        }

                        cell.Style.NumberFormat.Format = "0";
                    }
                },
                XLColor.FromHtml("#F2F2F2"),
                new Dictionary<int, XLColor>
                {
                    [quantityColumnNumber] = PerM2QuantityExcelColor
                });

            var perUnitSummaryRowNumber = currentRow;
            currentRow = AddSimpleExportSummaryRow(
                worksheet,
                currentRow,
                numColumns,
                $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerUnit})",
                new Dictionary<int, Action<IXLCell>>
                {
                    [quantityColumnNumber] = cell =>
                    {
                        if (useSumFormulas)
                        {
                            var perUnitRows = Enumerable.Range(0, dataRowCount)
                                .Where(index => rowQuantityPerUnitValues != null &&
                                    index < rowQuantityPerUnitValues.Count &&
                                    rowQuantityPerUnitValues[index] > 0)
                                .Select(index => dataStartRow + index);

                            cell.FormulaA1 = BuildExcelSumFormulaForSpecificRows(quantityColumnNumber, perUnitRows);
                        }
                        else
                        {
                            cell.Value = totalQuantityPerUnit;
                        }

                        cell.Style.NumberFormat.Format = "0";
                    }
                },
                XLColor.FromHtml("#F2F2F2"));

            var overallValues = new Dictionary<int, Action<IXLCell>>
            {
                [quantityColumnNumber] = cell =>
                {
                    if (useSumFormulas)
                    {
                        var quantityColumnLetter = XLHelper.GetColumnLetterFromNumber(quantityColumnNumber);
                        cell.FormulaA1 = $"=SUM({quantityColumnLetter}{perM2SummaryRowNumber}:{quantityColumnLetter}{perUnitSummaryRowNumber})";
                    }
                    else
                    {
                        cell.Value = totalQuantityPerM2 + totalQuantityPerUnit;
                    }

                    cell.Style.NumberFormat.Format = "0";
                }
            };

            var m2ColumnNumber = FindExportColumnIndex(headers, Inventar.Resources.Resource.M2Total) + 1;
            if (m2ColumnNumber > 0 && totalM2.HasValue)
            {
                overallValues[m2ColumnNumber] = cell =>
                {
                    if (useSumFormulas)
                    {
                        cell.FormulaA1 = BuildExcelSumFormulaForRange(m2ColumnNumber, dataStartRow, dataEndRow);
                    }
                    else
                    {
                        cell.Value = totalM2.Value;
                    }

                    cell.Style.NumberFormat.Format = "0.00";
                };
            }

            var priceColumnNumber = FindExportColumnIndex(headers,
                Inventar.Resources.Resource.TotalPrice,
                Inventar.Resources.Resource.Price,
                Inventar.Resources.Resource.Amount) + 1;
            if (priceColumnNumber > 0 && totalPrice.HasValue)
            {
                overallValues[priceColumnNumber] = cell =>
                {
                    if (useSumFormulas)
                    {
                        cell.FormulaA1 = BuildExcelSumFormulaForRange(priceColumnNumber, dataStartRow, dataEndRow);
                    }
                    else
                    {
                        cell.Value = totalPrice.Value;
                    }

                    cell.Style.NumberFormat.Format = "0.00\"€\"";
                };
            }

            var nextRow = AddSimpleExportSummaryRow(
                worksheet,
                currentRow,
                numColumns,
                $"{Inventar.Resources.Resource.Total}:",
                overallValues,
                XLColor.FromHtml("#D9EAD3"));

            if (colorZeroMonetaryValues && priceColumnNumber > 0)
            {
                ApplyZeroMonetaryConditionalFormat(worksheet.Range(currentRow, priceColumnNumber, currentRow, priceColumnNumber));
            }

            return nextRow;
        }

        private static string BuildPerDayExportFileName(PerDayPdfRequest request, string extension)
        {
            var hasStartDate = DateTime.TryParse(
                request.StartDate,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var startDate);
            var hasEndDate = DateTime.TryParse(
                request.EndDate,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var endDate);

            if (!hasStartDate || !hasEndDate)
            {
                return "Dnevnik." + extension;
            }

            return "Dnevnik "
                + startDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                + " - "
                + endDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                + "."
                + extension;
        }

        [HttpPost]
        public IActionResult GeneratePerDayPDF([FromBody] PerDayPdfRequest request)
        {
            try
            {
                if (request?.Days == null ||
                    request.Days.Count == 0 ||
                    request.ColumnHeaders == null ||
                    request.ColumnHeaders.Count != 4)
                {
                    _logger.LogError("GeneratePerDayPDF: missing or mismatched data and headers. {req}", request);
                    return BadRequest("Invalid request: missing data or column headers.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A5);
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font not found at path: {FontPath}", fontPath);
                    return StatusCode(500, "Font file is missing.");
                }

                PdfFont font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                // Heading
                document.Add(new Paragraph((request.Heading1 ?? "") + (request.Heading2 ?? ""))
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(10));

                if (!string.IsNullOrWhiteSpace(request.WarehouseSummary))
                {
                    document.Add(new Paragraph(request.WarehouseSummary)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SetFontSize(9)
                        .SetMarginBottom(8));
                }

                const int numColumns = 4;
                var table = new Table(numColumns).UseAllAvailableWidth();

                // Column headers
                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                foreach (var day in request.Days)
                {
                    table.AddCell(CreatePdfExportCell(
                        day.DateLabel,
                        bold: true,
                        backgroundColor: new DeviceRgb(235, 220, 237),
                        colSpan: numColumns));

                    foreach (var row in day.Rows)
                    {
                        table.AddCell(CreatePdfExportCell(row.CustomerName));
                        table.AddCell(CreatePdfExportCell($"{DecimalPrecision.Format(row.TotalPrice)} €"));
                        table.AddCell(CreatePdfExportCell(
                            row.TotalM2 > 0m ? $"{DecimalPrecision.Format(row.TotalM2)} m²" : string.Empty));
                        table.AddCell(CreatePdfExportCell(row.QuantityPerUnit.ToString(CultureInfo.InvariantCulture)));
                    }

                    AddPdfPerDayTotalsRow(
                        table,
                        request.ColumnHeaders,
                        numColumns,
                        day.TotalQuantityPerUnit,
                        day.TotalM2,
                        day.TotalPrice,
                        new DeviceRgb(255, 229, 191));
                }

                AddPdfPerDayTotalsRow(
                    table,
                    request.ColumnHeaders,
                    numColumns,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice);

                document.Add(table);
                document.Close();

                return File(
                    ms.ToArray(),
                    "application/pdf",
                    BuildPerDayExportFileName(request, "pdf"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating per-day PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GeneratePerDayExcel([FromBody] PerDayPdfRequest request)
        {
            try
            {
                if (request?.Days == null ||
                    request.Days.Count == 0 ||
                    request.ColumnHeaders == null ||
                    request.ColumnHeaders.Count != 4)
                {
                    _logger.LogError("GeneratePerDayExcel: missing or mismatched data and headers.");
                    return BadRequest("Invalid request: missing data or column headers.");
                }

                var numberOfColumns = request.ColumnHeaders.Count;
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(Inventar.Resources.Resource.PerDay);

                worksheet.Range(1, 1, 1, numberOfColumns).Merge().Value =
                    (request.Heading1 ?? string.Empty) + (request.Heading2 ?? string.Empty);
                StyleSimpleExportHeading(worksheet.Range(1, 1, 1, numberOfColumns));

                if (!string.IsNullOrWhiteSpace(request.WarehouseSummary))
                {
                    worksheet.Range(2, 1, 2, numberOfColumns).Merge().Value = request.WarehouseSummary;
                    StyleSimpleExportRow(worksheet.Range(2, 1, 2, numberOfColumns), XLColor.White, true);
                }

                const int headerRow = 4;
                for (var columnIndex = 0; columnIndex < numberOfColumns; columnIndex++)
                {
                    worksheet.Cell(headerRow, columnIndex + 1).Value = request.ColumnHeaders[columnIndex] ?? string.Empty;
                }
                StyleSimpleExportRow(worksheet.Range(headerRow, 1, headerRow, numberOfColumns), XLColor.LightGray, true);

                var currentRow = headerRow + 1;
                foreach (var day in request.Days)
                {
                    worksheet.Range(currentRow, 1, currentRow, numberOfColumns).Merge().Value = day.DateLabel;
                    StyleSimpleExportRow(
                        worksheet.Range(currentRow, 1, currentRow, numberOfColumns),
                        XLColor.FromHtml("#EBDCED"),
                        true);
                    currentRow++;

                    foreach (var row in day.Rows)
                    {
                        worksheet.Cell(currentRow, 1).Value = row.CustomerName;
                        worksheet.Cell(currentRow, 2).Value = row.TotalPrice;
                        worksheet.Cell(currentRow, 2).Style.NumberFormat.Format = "0.00\"€\"";
                        worksheet.Cell(currentRow, 3).Value = row.TotalM2;
                        worksheet.Cell(currentRow, 3).Style.NumberFormat.Format = "0.00";
                        worksheet.Cell(currentRow, 4).Value = row.QuantityPerUnit;
                        worksheet.Cell(currentRow, 4).Style.NumberFormat.Format = "0";
                        StyleSimpleExportRow(
                            worksheet.Range(currentRow, 1, currentRow, numberOfColumns),
                            XLColor.White);
                        currentRow++;
                    }

                    worksheet.Cell(currentRow, 1).Value = Inventar.Resources.Resource.Total;
                    worksheet.Cell(currentRow, 2).Value = day.TotalPrice;
                    worksheet.Cell(currentRow, 2).Style.NumberFormat.Format = "0.00\"€\"";
                    worksheet.Cell(currentRow, 3).Value = day.TotalM2;
                    worksheet.Cell(currentRow, 3).Style.NumberFormat.Format = "0.00";
                    worksheet.Cell(currentRow, 4).Value = day.TotalQuantityPerUnit;
                    worksheet.Cell(currentRow, 4).Style.NumberFormat.Format = "0";
                    StyleSimpleExportRow(
                        worksheet.Range(currentRow, 1, currentRow, numberOfColumns),
                        XLColor.FromHtml("#FFF0AD"),
                        true);
                    currentRow++;
                }

                worksheet.Cell(currentRow, 1).Value = Inventar.Resources.Resource.Total;
                worksheet.Cell(currentRow, 2).Value = request.TotalPrice;
                worksheet.Cell(currentRow, 2).Style.NumberFormat.Format = "0.00\"€\"";
                worksheet.Cell(currentRow, 3).Value = request.TotalM2;
                worksheet.Cell(currentRow, 3).Style.NumberFormat.Format = "0.00";
                worksheet.Cell(currentRow, 4).Value = request.TotalQuantityPerUnit;
                worksheet.Cell(currentRow, 4).Style.NumberFormat.Format = "0";
                StyleSimpleExportRow(
                    worksheet.Range(currentRow, 1, currentRow, numberOfColumns),
                    XLColor.FromHtml("#D9EAD3"),
                    true);
                var finalRow = currentRow + 1;

                worksheet.SheetView.FreezeRows(headerRow);
                worksheet.PageSetup.PageOrientation = XLPageOrientation.Portrait;
                worksheet.PageSetup.PaperSize = XLPaperSize.A5Paper;
                worksheet.PageSetup.CenterHorizontally = true;
                ApplyNarrowExcelMargins(worksheet.PageSetup);
                worksheet.PageSetup.PagesWide = 1;
                worksheet.PageSetup.PrintAreas.Add(
                    "A1:" + XLHelper.GetColumnLetterFromNumber(numberOfColumns) + (finalRow - 1));

                using var stream = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook);
                workbook.SaveAs(stream);
                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    BuildPerDayExportFileName(request, "xlsx"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating per-day Excel.");
                return StatusCode(500, "An error occurred while generating the Excel file.");
            }
        }

        [HttpPost]
        public IActionResult GeneratePerProductsUngroupedPDF([FromBody] PerProductsPdfRequest request)
        {
            try
            {
                if (request == null || request.Data == null || request.Data.Count == 0 || request.ColumnHeaders == null)
                {
                    _logger.LogError("GeneratePerProductsUngroupedPDF:  missing data or headers {req}", request);
                    return BadRequest("Invalid request: missing data or headers.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4.Rotate());
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font file not found at {FontPath}", fontPath);
                    return StatusCode(500, "Font file not found.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                // Heading
                document.Add(new Paragraph(request.Heading1 ?? "")
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(5));

                var headerTable = new Table(new float[] { 1, 1 }).UseAllAvailableWidth().SetBorder(Border.NO_BORDER);
                headerTable.AddCell(new Cell().Add(new Paragraph(request.Heading2 ?? "").SimulateBold())
                    .SetBorder(Border.NO_BORDER).SetTextAlignment(TextAlignment.LEFT));
                headerTable.AddCell(new Cell().Add(new Paragraph(request.Heading3 ?? ""))
                    .SetBorder(Border.NO_BORDER).SetTextAlignment(TextAlignment.RIGHT));
                document.Add(headerTable);
                document.Add(new Paragraph("\n"));

                int numColumns = request.Data[0].Length;
                var table = new Table(numColumns).UseAllAvailableWidth();

                // Column headers
                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                // Filters
                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numColumns,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                    columnHeaders: request.ColumnHeaders);

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders,
                    numColumns,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice);

                document.Add(table);
                AddPdfProductNumberSummaryTable(
                    document,
                    request.ColumnHeaders,
                    request.Data,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues);
                document.Close();

                string sanitizedCustomerName = string.Join("_", request.CustomerName.Split(Path.GetInvalidFileNameChars()));
                string fileName = $"Po_proizvodima_(Negrupisano)_{sanitizedCustomerName}.pdf";

                return File(ms.ToArray(), "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating ungrouped per-products PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GeneratePerProductsGroupedPDF([FromBody] PerProductsPdfRequest request)
        {
            try
            {
                if (request == null || request.Data == null || request.Data.Count == 0 || request.ColumnHeaders == null)
                {
                    _logger.LogError("GeneratePerProductsGroupedPDF:  missing data or headers {req}", request);
                    return BadRequest("Invalid request: missing data or headers.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4);
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogError("Font file missing: {FontPath}", fontPath);
                    return StatusCode(500, "Required font file is missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                // Heading
                document.Add(new Paragraph(request.Heading1 ?? "")
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(5));

                var headerTable = new Table(new float[] { 1, 1 }).UseAllAvailableWidth();
                headerTable.SetBorder(Border.NO_BORDER);
                headerTable.AddCell(new Cell().Add(new Paragraph(request.Heading2 ?? "").SimulateBold())
                    .SetBorder(Border.NO_BORDER).SetTextAlignment(TextAlignment.LEFT));
                headerTable.AddCell(new Cell().Add(new Paragraph(request.Heading3 ?? ""))
                    .SetBorder(Border.NO_BORDER).SetTextAlignment(TextAlignment.RIGHT));
                document.Add(headerTable);
                document.Add(new Paragraph("\n"));

                int numColumns = request.Data[0].Length;

                var table = new Table(numColumns).UseAllAvailableWidth();

                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numColumns,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                    columnHeaders: request.ColumnHeaders);

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders,
                    numColumns,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice);

                document.Add(table);

                if (request.IncludeProductNumberSummaryTable)
                {
                    AddPdfProductNumberSummaryTable(
                        document,
                        request.ColumnHeaders,
                        request.Data,
                        request.RowQuantityPerM2Values,
                        request.RowQuantityPerUnitValues);
                }

                document.Close();

                string sanitizedName = string.Join("_", request.CustomerName.Split(Path.GetInvalidFileNameChars()));
                string filename = $"Po_proizvodima_(Grupisano)_{sanitizedName}.pdf";

                return File(ms.ToArray(), "application/pdf", filename);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating grouped products PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GenerateDetailsGroupedPdf([FromBody] DetailsGroupedPdfRequest request)
        {
            try
            {
                if (request == null || request.Data == null || request.Data.Count == 0 || request.ColumnHeaders == null)
                {
                    _logger.LogError("GenerateDetailsGroupedPdf:  missing data or headers {req}", request);
                    return BadRequest("Invalid request: missing data or headers.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4.Rotate());
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogWarning("Font file not found at path: {Path}", fontPath);
                    return StatusCode(500, "Required font file is missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                // Headings
                document.Add(new Paragraph(request.Heading1 ?? "")
                    .SetTextAlignment(TextAlignment.CENTER).SimulateBold().SetFontSize(12).SetMarginBottom(5));

                document.Add(new Paragraph($"{request.Heading2}{request.Heading3}")
                    .SetTextAlignment(TextAlignment.CENTER).SimulateBold().SetFontSize(12).SetMarginBottom(5));

                // Labels table
                var labeleTable = new Table(new float[] { 1f, 2f }).UseAllAvailableWidth()
                    .SetMarginBottom(10).SetFontSize(8);

                void AddRow(string label, string value)
                {
                    labeleTable.AddCell(new Cell().Add(new Paragraph(label).SimulateBold()).SetBackgroundColor(ColorConstants.CYAN));
                    labeleTable.AddCell(new Cell().Add(new Paragraph(value ?? "")).SetTextAlignment(TextAlignment.LEFT));
                }

                AddRow(@Inventar.Resources.Resource.ProductNumber, request.ProductNumber);
                AddRow(@Inventar.Resources.Resource.Name, request.Name);
                AddRow(@Inventar.Resources.Resource.Size, request.Size);
                AddRow("M²", request.M2PerProduct);

                document.Add(labeleTable);

                int numColumns = request.Data[0].Length;
                var table = new Table(numColumns).UseAllAvailableWidth();

                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";

                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numColumns,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                    columnHeaders: request.ColumnHeaders);

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders,
                    numColumns,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice);

                document.Add(table);
                document.Close();

                string sanitizedCustomerName = string.Join("_", request.CustomerName.Split(Path.GetInvalidFileNameChars()));
                string filename = $"Po_proizvodima_detaljno_(Grupisano)_{sanitizedCustomerName}.pdf";

                return File(ms.ToArray(), "application/pdf", filename);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating grouped details PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GenerateDetailsUngroupedPdf([FromBody] DetailsUngroupedPdfRequest request)
        {
            try
            {
                if (request == null || request.Data == null || request.Data.Count == 0 || request.ColumnHeaders == null)
                {
                    _logger.LogError("GenerateDetailsUngroupedPdf:  missing data or headers {req}", request);
                    return BadRequest("Invalid PDF request.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4);
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogWarning("Font not found at path: {Path}", fontPath);
                    return StatusCode(500, "Font file is missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                var heading1 = new Paragraph(request.Heading1 ?? "")
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(5);
                document.Add(heading1);

                var heading2 = new Paragraph($"{request.Heading2}{request.Heading3}")
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(5);
                document.Add(heading2);

                var labeleTable = new Table(new float[] { 1f, 2f }).UseAllAvailableWidth();
                labeleTable.SetMarginBottom(10).SetFontSize(8);

                void AddRow(string label, string value)
                {
                    labeleTable.AddCell(new Cell().Add(new Paragraph(label).SimulateBold()).SetBackgroundColor(ColorConstants.CYAN));
                    labeleTable.AddCell(new Cell().Add(new Paragraph(value ?? "")).SetTextAlignment(TextAlignment.LEFT));
                }

                AddRow(@Inventar.Resources.Resource.ProductID, request.ProductId);
                AddRow(@Inventar.Resources.Resource.ProductNumber, request.ProductNumber);
                AddRow(@Inventar.Resources.Resource.Name, request.Name);
                AddRow("Model", request.Model);
                AddRow(@Inventar.Resources.Resource.Color, request.Color);
                AddRow(@Inventar.Resources.Resource.Size, request.Size);
                AddRow("M²", request.M2PerProduct);

                document.Add(labeleTable);

                int numColumns = request.Data[0].Length;
                var table = new Table(numColumns).UseAllAvailableWidth();

                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";

                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numColumns,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(request.ColumnHeaders, Inventar.Resources.Resource.TotalQuantity, Inventar.Resources.Resource.Quantity),
                    columnHeaders: request.ColumnHeaders);

                AddPdfSplitTotalsRows(
                    table,
                    request.ColumnHeaders,
                    numColumns,
                    request.TotalQuantityPerM2,
                    request.TotalQuantityPerUnit,
                    request.TotalM2,
                    request.TotalPrice);

                document.Add(table);
                document.Close();

                // Sanitize filename to remove invalid characters
                string sanitizedCustomerName = string.Join("_", request.CustomerName.Split(Path.GetInvalidFileNameChars()));
                string fileName = $"Po_proizvodima_detaljno_(Negrupisano)_{sanitizedCustomerName}.pdf";

                return File(ms.ToArray(), "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating details ungrouped PDF.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GenerateInventoryPDF([FromBody] InventoryPdfRequest request)
        {
            try
            {
                if (request == null || request.ColumnHeaders == null || request.Data == null)
                {
                    _logger.LogError("GenerateInventoryPDF:  missing data or headers {req}", request);
                    return BadRequest("Invalid request data.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A4.Rotate());
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");

                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogWarning("Font file not found at {Path}", fontPath);
                    return StatusCode(500, "Font file is missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);
                var canSeeInventoryTotals = User.IsInRole("admin") || User.IsInRole("superadmin");

                AddPdfExportHeading(document, request.Heading, request.FilterSummary, 12, 10);

                int numColumns = request.ColumnHeaders.Count;
                var table = new Table(numColumns).UseAllAvailableWidth();

                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                AddPdfDataRows(
                    table,
                    request.Data,
                    numColumns,
                    request.RowQuantityPerM2Values,
                    request.RowQuantityPerUnitValues,
                    FindExportColumnIndex(
                        request.ColumnHeaders,
                        Inventar.Resources.Resource.TotalQuantity,
                        Inventar.Resources.Resource.Quantity,
                        Inventar.Resources.Resource.QuantityOrM2),
                    columnHeaders: request.ColumnHeaders);

                if (canSeeInventoryTotals)
                {
                    if (request.IsWarehouseGroupedCompact)
                    {
                        AddPdfWarehouseGroupedInventoryTotals(
                            table,
                            numColumns,
                            request.TotalQuantityPerM2,
                            request.TotalQuantityPerUnit,
                            request.IncludeTotalM2 ? request.TotalM2 : null,
                            request.IncludeUnitTotals,
                            request.IncludeM2Totals);
                    }
                    else
                    {
                        AddPdfSplitTotalsRows(
                            table,
                            request.ColumnHeaders,
                            numColumns,
                            request.TotalQuantityPerM2,
                            request.TotalQuantityPerUnit,
                            request.IncludeTotalM2 ? request.TotalM2 : null,
                            null);
                    }
                }

                document.Add(table);

                if (request.IncludeProductNumberSummaryTable)
                {
                    AddPdfProductNumberSummaryTable(
                        document,
                        request.ColumnHeaders,
                        request.Data,
                        request.RowQuantityPerM2Values,
                        request.RowQuantityPerUnitValues);
                }

                document.Close();

                return File(ms.ToArray(), "application/pdf", "Inventar.pdf");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating inventory PDF.");
                return StatusCode(500, "An error occurred while generating the inventory PDF.");
            }
        }

        [HttpPost]
        public IActionResult GeneratePaymentHistoryPDF([FromBody] PaymentPdfRequest request)
        {
            try
            {
                if (request == null || request.ColumnHeaders == null || request.Data == null)
                {
                    _logger.LogError("GeneratePaymentHistoryPDF:  missing data or headers {req}", request);
                    return BadRequest("Invalid request data.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A5);
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogWarning("Font file not found: {FontPath}", fontPath);
                    return StatusCode(500, "Font file missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                var heading = new Paragraph(request.Heading)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(10);
                document.Add(heading);

                int numColumns = request.Data.Count > 0 ? request.Data[0].Length - 1 : request.ColumnHeaders.Count;
                var table = new Table(numColumns).UseAllAvailableWidth();

                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";
                    if (i == 2 && DateTime.TryParse(request.MinDate, out var minDate) && DateTime.TryParse(request.MaxDate, out var maxDate))
                    {
                        filterValue = $"{minDate:dd-MM-yyyy} - {maxDate:dd-MM-yyyy}";
                    }

                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                foreach (var row in request.Data)
                {
                    for (int i = 0; i < numColumns; i++)
                    {
                        table.AddCell(new Cell()
                            .Add(new Paragraph(row.ElementAtOrDefault(i) ?? ""))
                            .SetTextAlignment(TextAlignment.CENTER)
                            .SetPadding(5));
                    }
                }

                table.AddCell(new Cell(1, numColumns)
                    .Add(new Paragraph($"{@Inventar.Resources.Resource.Total}: {request.TotalPrice}€"))
                    .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetPadding(5));

                document.Add(table);
                document.Close();

                return File(ms.ToArray(), "application/pdf", "Istorija_plaćanja.pdf");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating PDF for payment history.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        [HttpPost]
        public IActionResult GenerateDebtHistoryPdf([FromBody] DebtHistoryRequest request)
        {
            try
            {
                if (request == null || request.ColumnHeaders == null || request.Data == null)
                {
                    _logger.LogError("DebtHistoryRequest:  missing data or headers {req}", request);
                    return BadRequest("Invalid request data.");
                }

                using var ms = new MemoryStream();
                var writer = new PdfWriter(ms);
                var pdf = new PdfDocument(writer);
                var document = new Document(pdf, PageSize.A5);
                document.SetMargins(20, 20, 20, 20);

                string fontPath = Path.Combine(_env.WebRootPath, "fonts", "arial.ttf");
                if (!System.IO.File.Exists(fontPath))
                {
                    _logger.LogWarning("Font file not found: {FontPath}", fontPath);
                    return StatusCode(500, "Font file missing.");
                }

                var font = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H, EmbeddingStrategy.PREFER_EMBEDDED);
                document.SetFont(font);
                document.SetFontSize(10);
                ExportPrintDateHelper.AddPdfHeader(pdf, font);

                var heading = new Paragraph(request.Heading)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetFontSize(12)
                    .SetMarginBottom(10);
                document.Add(heading);

                int numColumns = request.Data.Count > 0 ? request.Data[0].Length - 1 : request.ColumnHeaders.Count;
                var table = new Table(numColumns).UseAllAvailableWidth();

                foreach (var header in request.ColumnHeaders)
                {
                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(header))
                        .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                for (int i = 0; i < numColumns; i++)
                {
                    string filterValue = request.Filters?.GetValueOrDefault(i) ?? "";
                    if (i == 1 && DateTime.TryParse(request.MinDate, out var minDate) && DateTime.TryParse(request.MaxDate, out var maxDate))
                    {
                        filterValue = $"{minDate:dd-MM-yyyy} - {maxDate:dd-MM-yyyy}";
                    }

                    table.AddHeaderCell(new Cell()
                        .Add(new Paragraph(filterValue))
                        .SetBackgroundColor(ColorConstants.YELLOW)
                        .SetTextAlignment(TextAlignment.CENTER)
                        .SimulateBold());
                }

                foreach (var row in request.Data)
                {
                    for (int i = 0; i < numColumns; i++)
                    {
                        table.AddCell(new Cell()
                            .Add(new Paragraph(row.ElementAtOrDefault(i) ?? ""))
                            .SetTextAlignment(TextAlignment.CENTER)
                            .SetPadding(5));
                    }
                }

                table.AddCell(new Cell(1, numColumns)
                    .Add(new Paragraph($"{@Inventar.Resources.Resource.Total}: {request.TotalDebt}€"))
                    .SetBackgroundColor(ColorConstants.LIGHT_GRAY)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SimulateBold()
                    .SetPadding(5));

                document.Add(table);
                document.Close();

                return File(ms.ToArray(), "application/pdf", "Istorija_dugovanja.pdf");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating PDF for debt history.");
                return StatusCode(500, "An error occurred while generating the PDF.");
            }
        }

        // Receipt exports post one hidden value per sale property, so large grouped sales exceed MVC's default 1,024-value limit.
        [HttpPost]
        [RequestFormLimits(ValueCountLimit = 8_192)]
        public async Task<FileContentResult> Faktura(
            string custName,
            string vrijemeProdaje,
            DateTime? saleTime,
            bool isSeparatedSale,
            string? warehouseSummary,
            List<SaleDetailsViewModel> model)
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
                var timeOfSaleLabel = Inventar.Resources.Resource.ResourceManager.GetString("TimeOfSale")
                    ?? Inventar.Resources.Resource.SaleTime;
                ExportPrintDateHelper.AddPdfHeader(
                    pdf,
                    font,
                    rightHeaderText: $"{timeOfSaleLabel}: {vrijemeProdaje}");

                var groupedProducts = BuildReceiptWithSellerRows(model);
                var actualSaleSummary = BuildSaleExportScopeSummary(
                    model.Select(item => item.Warehouse),
                    model.Select(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri) || item.M2PerUnit.HasValue));

                var headerTable = new Table(3)
                                    .UseAllAvailableWidth()
                                    .SetMarginBottom(5);

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph($"{@Inventar.Resources.Resource.Seller}: {model[0].Seller}"))
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.LEFT));

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph($"{custName.ToUpper().Trim()}").SetFontSize(10).SimulateBold())
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.CENTER));

                headerTable.AddCell(new Cell()
                    .Add(new Paragraph(actualSaleSummary))
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.RIGHT));

                document.Add(headerTable);
                document.Add(new Paragraph("\n"));


                var table = new Table(9).UseAllAvailableWidth();

                if (User.Identity.IsAuthenticated && (User.IsInRole("admin") || User.IsInRole("superadmin")))
                {
                    string[] headers = { @Inventar.Resources.Resource.ProductNumber, @Inventar.Resources.Resource.Name, @Inventar.Resources.Resource.Price, "Rabat %" ,@Inventar.Resources.Resource.Size, @Inventar.Resources.Resource.Quantity, "m²", @Inventar.Resources.Resource.M2Total, @Inventar.Resources.Resource.Amount };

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

                    decimal totalPrice = 0;
                    decimal totalM2 = 0;
                    int totalQuantityPerM2 = 0;
                    int totalQuantityPerUnit = 0;

                    foreach (var item in groupedProducts)
                    {
                        var isM2Like = QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri) || item.M2PerUnit.HasValue;

                        table.AddCell(CreateCenteredCell(item.ProductNumber));
                        table.AddCell(CreateCenteredCell(item.Name));
                        table.AddCell(CreateCenteredCell(
                            $"{DecimalPrecision.Format(item.Price)}€",
                            item.Price == 0m ? ZeroMonetaryPdfColor : null));
                        table.AddCell(CreateCenteredCell(DecimalPrecision.FormatOrEmpty(item.Rabat)));
                        table.AddCell(CreateCenteredCell(item.Size));
                        table.AddCell(CreateCenteredCell(
                            item.Quantity.ToString(),
                            isM2Like ? PerM2QuantityPdfColor : null));
                        table.AddCell(CreateCenteredCell(DecimalPrecision.FormatOrEmpty(item.M2PerUnit)));
                        table.AddCell(CreateCenteredCell(DecimalPrecision.FormatOrEmpty(item.M2Total)));
                        table.AddCell(CreateCenteredCell(
                            $"{DecimalPrecision.Format(item.PriceTotal)}€",
                            item.PriceTotal == 0m ? ZeroMonetaryPdfColor : null));

                        totalPrice += item.PriceTotal;
                        totalM2 += item.M2Total ?? 0m;
                        if (isM2Like)
                        {
                            totalQuantityPerM2 += item.Quantity;
                        }
                        else
                        {
                            totalQuantityPerUnit += item.Quantity;
                        }
                    }

                    AddPdfSplitTotalsRows(
                        table,
                        headers,
                        headers.Length,
                        totalQuantityPerM2,
                        totalQuantityPerUnit,
                        totalM2,
                        totalPrice,
                        colorZeroMonetaryValues: true);
                }

                document.Add(table);
                if (User.Identity?.IsAuthenticated == true && (User.IsInRole("admin") || User.IsInRole("superadmin")))
                {
                    var productNumberSummary = BuildReceiptProductNumberSummaryData(groupedProducts);
                    AddPdfProductNumberSummaryTable(
                        document,
                        productNumberSummary.Headers,
                        productNumberSummary.Rows,
                        productNumberSummary.QuantityPerM2Values,
                        productNumberSummary.QuantityPerUnitValues);
                }
                document.Close();
                var fileName = await BuildSaleExportFileNameAsync(
                    custName,
                    saleTime,
                    model.Select(item => item.Warehouse),
                    "Faktura",
                    "pdf",
                    isSeparatedSale);

                return File(stream.ToArray(), "application/pdf", fileName);

                //return stream.ToArray();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PDF generation failed for purchase: {Customer}", custName);
                throw;
            }

        }

        [HttpPost]
        [RequestFormLimits(ValueCountLimit = 8_192)]
        public async Task<IActionResult> FakturaExcel(
            string custName,
            string vrijemeProdaje,
            DateTime? saleTime,
            bool isSeparatedSale,
            string? warehouseSummary,
            List<SaleDetailsViewModel> model)
        {
            if (model == null || model.Count == 0)
            {
                return BadRequest("No sale rows were provided for the Excel receipt.");
            }

            try
            {
                var groupedProducts = BuildReceiptWithSellerRows(model);
                var actualSaleSummary = BuildSaleExportScopeSummary(
                    model.Select(item => item.Warehouse),
                    model.Select(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri) || item.M2PerUnit.HasValue));
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add(Inventar.Resources.Resource.Receipt);
                worksheet.Style.Font.FontSize = 13;

                var includeDiscountedPriceColumn = User.Identity?.IsAuthenticated == true &&
                    (User.IsInRole("admin") || User.IsInRole("superadmin"));
                const int priceColumnNumber = 3;
                const int discountColumnNumber = 4;
                var discountedPriceColumnNumber = includeDiscountedPriceColumn ? 5 : (int?)null;
                var widthColumnNumber = includeDiscountedPriceColumn ? 6 : 5;
                var sizeSeparatorColumnNumber = widthColumnNumber + 1;
                var lengthColumnNumber = widthColumnNumber + 2;
                var quantityColumnNumber = widthColumnNumber + 3;
                var m2PerUnitColumnNumber = widthColumnNumber + 4;
                var m2TotalColumnNumber = widthColumnNumber + 5;
                var amountColumnNumber = widthColumnNumber + 6;
                var visibleLastColumnNumber = amountColumnNumber;
                var helperColumnNumber = visibleLastColumnNumber + 1;
                const int headerRow = 3;
                var priceColumnLetter = XLHelper.GetColumnLetterFromNumber(priceColumnNumber);
                var discountColumnLetter = XLHelper.GetColumnLetterFromNumber(discountColumnNumber);
                var widthColumnLetter = XLHelper.GetColumnLetterFromNumber(widthColumnNumber);
                var lengthColumnLetter = XLHelper.GetColumnLetterFromNumber(lengthColumnNumber);
                var quantityColumnLetter = XLHelper.GetColumnLetterFromNumber(quantityColumnNumber);
                var m2PerUnitColumnLetter = XLHelper.GetColumnLetterFromNumber(m2PerUnitColumnNumber);
                var m2TotalColumnLetter = XLHelper.GetColumnLetterFromNumber(m2TotalColumnNumber);
                var helperColumnLetter = XLHelper.GetColumnLetterFromNumber(helperColumnNumber);

                worksheet.Range(1, 1, 1, 3).Merge().Value = $"{Inventar.Resources.Resource.Seller}: {groupedProducts[0].Seller}";
                StyleSimpleExportSubheading(worksheet.Range(1, 1, 1, 3));

                worksheet.Range(1, 4, 1, 8).Merge().Value = (custName ?? string.Empty).Trim().ToUpper(CultureInfo.CurrentCulture);
                StyleSimpleExportHeading(worksheet.Range(1, 4, 1, 8));
                worksheet.Range(1, 4, 1, 8).Style.Font.FontSize = 18;

                worksheet.Range(1, 9, 1, visibleLastColumnNumber).Merge().Value =
                    $"{Inventar.Resources.Resource.Time}: {vrijemeProdaje}{(string.IsNullOrWhiteSpace(actualSaleSummary) ? string.Empty : $" | {actualSaleSummary}")}";
                StyleSimpleExportSubheading(worksheet.Range(1, 9, 1, visibleLastColumnNumber));

                worksheet.Cell(headerRow, 1).Value = Inventar.Resources.Resource.ProductNumber;
                worksheet.Cell(headerRow, 2).Value = Inventar.Resources.Resource.Name;
                worksheet.Cell(headerRow, priceColumnNumber).Value = Inventar.Resources.Resource.Price;
                worksheet.Cell(headerRow, discountColumnNumber).Value = "Rabat %";
                if (discountedPriceColumnNumber.HasValue)
                {
                    worksheet.Cell(headerRow, discountedPriceColumnNumber.Value).Value = "€ - %";
                }
                worksheet.Range(headerRow, widthColumnNumber, headerRow, lengthColumnNumber).Merge().Value = Inventar.Resources.Resource.Size;
                worksheet.Cell(headerRow, quantityColumnNumber).Value = Inventar.Resources.Resource.Quantity;
                worksheet.Cell(headerRow, m2PerUnitColumnNumber).Value = "m²";
                worksheet.Cell(headerRow, m2TotalColumnNumber).Value = Inventar.Resources.Resource.M2Total;
                worksheet.Cell(headerRow, amountColumnNumber).Value = Inventar.Resources.Resource.Amount;
                StyleSimpleExportRow(worksheet.Range(headerRow, 1, headerRow, visibleLastColumnNumber), XLColor.LightGray, true);

                var quantityPerM2Rows = new List<int>();
                var quantityPerUnitRows = new List<int>();
                var currentRow = headerRow + 1;
                foreach (var item in groupedProducts)
                {
                    var hasM2PerUnitValue = item.M2PerUnit.HasValue;
                    var isPerM2 = item.PerM2 || hasM2PerUnitValue;
                    var isM2Like = QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri) || hasM2PerUnitValue;

                    worksheet.Cell(currentRow, 1).Value = item.ProductNumber ?? string.Empty;
                    worksheet.Cell(currentRow, 2).Value = item.Name ?? string.Empty;
                    worksheet.Cell(currentRow, priceColumnNumber).Value = DecimalPrecision.Round(item.Price);
                    worksheet.Cell(currentRow, priceColumnNumber).Style.NumberFormat.Format = "0.00\"€\"";
                    worksheet.Cell(currentRow, discountColumnNumber).Value = item.Rabat;
                    worksheet.Cell(currentRow, discountColumnNumber).Style.NumberFormat.Format = "0.00";
                    if (discountedPriceColumnNumber.HasValue)
                    {
                        worksheet.Cell(currentRow, discountedPriceColumnNumber.Value).FormulaA1 =
                            $"=ROUND({priceColumnLetter}{currentRow}*(1-IF({discountColumnLetter}{currentRow}=\"\",0,{discountColumnLetter}{currentRow})/100),2)";
                        worksheet.Cell(currentRow, discountedPriceColumnNumber.Value).Style.NumberFormat.Format = "0.00\"€\"";
                        worksheet.Cell(currentRow, discountedPriceColumnNumber.Value).Style.Font.Bold = true;
                    }
                    worksheet.Cell(currentRow, sizeSeparatorColumnNumber).Value = item.Width.HasValue || item.Length.HasValue ? "X" : string.Empty;
                    worksheet.Cell(currentRow, quantityColumnNumber).Value = item.Quantity;
                    worksheet.Cell(currentRow, quantityColumnNumber).Style.NumberFormat.Format = "0";
                    worksheet.Cell(currentRow, helperColumnNumber).Value = item.PoMjeri
                        ? "PM"
                        : isPerM2 ? "M" : string.Empty;

                    if (item.Width.HasValue)
                    {
                        worksheet.Cell(currentRow, widthColumnNumber).Value = item.Width.Value;
                        worksheet.Cell(currentRow, widthColumnNumber).Style.NumberFormat.Format = "0";
                    }

                    if (item.Length.HasValue)
                    {
                        worksheet.Cell(currentRow, lengthColumnNumber).Value = item.Length.Value;
                        worksheet.Cell(currentRow, lengthColumnNumber).Style.NumberFormat.Format = "0";
                    }

                    worksheet.Cell(currentRow, m2PerUnitColumnNumber).FormulaA1 =
                        $"=IF(OR({helperColumnLetter}{currentRow}=\"M\",{helperColumnLetter}{currentRow}=\"PM\"),IF(OR({widthColumnLetter}{currentRow}=\"\",{lengthColumnLetter}{currentRow}=\"\"),\"\",ROUND({widthColumnLetter}{currentRow}*{lengthColumnLetter}{currentRow}/10000,2)),\"\")";
                    worksheet.Cell(currentRow, m2PerUnitColumnNumber).Style.NumberFormat.Format = "0.00";
                    worksheet.Cell(currentRow, m2TotalColumnNumber).FormulaA1 =
                        $"=IF(OR({helperColumnLetter}{currentRow}=\"M\",{helperColumnLetter}{currentRow}=\"PM\"),IF({m2PerUnitColumnLetter}{currentRow}=\"\",\"\",ROUND({m2PerUnitColumnLetter}{currentRow}*{quantityColumnLetter}{currentRow},2)),\"\")";
                    worksheet.Cell(currentRow, m2TotalColumnNumber).Style.NumberFormat.Format = "0.00";
                    worksheet.Cell(currentRow, amountColumnNumber).FormulaA1 =
                        $"=ROUND(ROUND(IF({helperColumnLetter}{currentRow}=\"M\",{priceColumnLetter}{currentRow}*{m2TotalColumnLetter}{currentRow},IF({helperColumnLetter}{currentRow}=\"PM\",{priceColumnLetter}{currentRow}*MAX({lengthColumnLetter}{currentRow},100)/100*{quantityColumnLetter}{currentRow},{priceColumnLetter}{currentRow}*{quantityColumnLetter}{currentRow})),2)*(1-IF({discountColumnLetter}{currentRow}=\"\",0,{discountColumnLetter}{currentRow})/100),2)";
                    worksheet.Cell(currentRow, amountColumnNumber).Style.NumberFormat.Format = "0.00\"€\"";

                    StyleSimpleExportRow(worksheet.Range(currentRow, 1, currentRow, visibleLastColumnNumber), XLColor.White);
                    if (discountedPriceColumnNumber.HasValue)
                    {
                        worksheet.Cell(currentRow, discountedPriceColumnNumber.Value).Style.Font.Bold = true;
                    }

                    if (isM2Like)
                    {
                        worksheet.Cell(currentRow, quantityColumnNumber).Style.Font.FontColor = PerM2QuantityExcelColor;
                        quantityPerM2Rows.Add(currentRow);
                    }
                    else
                    {
                        quantityPerUnitRows.Add(currentRow);
                    }

                    currentRow++;
                }

                var dataStartRow = headerRow + 1;
                var dataEndRow = currentRow - 1;
                var totalsPerM2Row = dataEndRow + 1;
                var totalsPerUnitRow = totalsPerM2Row + 1;
                var totalsRow = totalsPerUnitRow + 1;

                void StyleReceiptTotalsRow(int rowNumber, XLColor backgroundColor)
                {
                    StyleSimpleExportRow(
                        worksheet.Range(rowNumber, 1, rowNumber, visibleLastColumnNumber),
                        backgroundColor,
                        true);
                }

                worksheet.Range(totalsPerM2Row, 1, totalsPerM2Row, lengthColumnNumber).Merge().Value =
                    $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerM2})";
                worksheet.Cell(totalsPerM2Row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                worksheet.Cell(totalsPerM2Row, quantityColumnNumber).FormulaA1 =
                    BuildExcelSumFormulaForSpecificRows(quantityColumnNumber, quantityPerM2Rows);
                worksheet.Cell(totalsPerM2Row, quantityColumnNumber).Style.NumberFormat.Format = "0";
                StyleReceiptTotalsRow(totalsPerM2Row, XLColor.FromHtml("#F2F2F2"));
                worksheet.Cell(totalsPerM2Row, quantityColumnNumber).Style.Font.FontColor = PerM2QuantityExcelColor;

                worksheet.Range(totalsPerUnitRow, 1, totalsPerUnitRow, lengthColumnNumber).Merge().Value =
                    $"{Inventar.Resources.Resource.TotalQuantity} ({Inventar.Resources.Resource.PerUnit})";
                worksheet.Cell(totalsPerUnitRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                worksheet.Cell(totalsPerUnitRow, quantityColumnNumber).FormulaA1 =
                    BuildExcelSumFormulaForSpecificRows(quantityColumnNumber, quantityPerUnitRows);
                worksheet.Cell(totalsPerUnitRow, quantityColumnNumber).Style.NumberFormat.Format = "0";
                StyleReceiptTotalsRow(totalsPerUnitRow, XLColor.FromHtml("#F2F2F2"));

                worksheet.Range(totalsRow, 1, totalsRow, lengthColumnNumber).Merge().Value = $"{Inventar.Resources.Resource.Total}:";
                worksheet.Cell(totalsRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                worksheet.Cell(totalsRow, quantityColumnNumber).FormulaA1 =
                    $"=SUM({quantityColumnLetter}{totalsPerM2Row}:{quantityColumnLetter}{totalsPerUnitRow})";
                worksheet.Cell(totalsRow, quantityColumnNumber).Style.NumberFormat.Format = "0";
                worksheet.Cell(totalsRow, m2TotalColumnNumber).FormulaA1 =
                    BuildExcelSumFormulaForRange(m2TotalColumnNumber, dataStartRow, dataEndRow);
                worksheet.Cell(totalsRow, m2TotalColumnNumber).Style.NumberFormat.Format = "0.00";
                worksheet.Cell(totalsRow, amountColumnNumber).FormulaA1 =
                    BuildExcelSumFormulaForRange(amountColumnNumber, dataStartRow, dataEndRow);
                worksheet.Cell(totalsRow, amountColumnNumber).Style.NumberFormat.Format = "0.00\"€\"";
                StyleReceiptTotalsRow(totalsRow, XLColor.FromHtml("#D9EAD3"));

                ApplyZeroMonetaryConditionalFormat(
                    worksheet.Range(dataStartRow, priceColumnNumber, dataEndRow, priceColumnNumber));
                if (discountedPriceColumnNumber.HasValue)
                {
                    ApplyZeroMonetaryConditionalFormat(
                        worksheet.Range(dataStartRow, discountedPriceColumnNumber.Value, dataEndRow, discountedPriceColumnNumber.Value));
                }
                ApplyZeroMonetaryConditionalFormat(
                    worksheet.Range(dataStartRow, amountColumnNumber, totalsRow, amountColumnNumber));

                worksheet.Range(headerRow, 1, totalsRow, visibleLastColumnNumber).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                worksheet.Range(headerRow, 1, totalsRow, visibleLastColumnNumber).Style.Border.InsideBorder = XLBorderStyleValues.Thin;

                var productNumberSummary = BuildReceiptProductNumberSummaryData(groupedProducts);
                var productNumberSummaryRows = BuildProductNumberSummaryRows(
                    productNumberSummary.Headers,
                    productNumberSummary.Rows,
                    productNumberSummary.QuantityPerM2Values,
                    productNumberSummary.QuantityPerUnitValues,
                    m2First: true);
                var lastUsedRow = AddLinkedExcelProductNumberSummaryTable(
                    worksheet,
                    totalsRow + 2,
                    dataStartRow,
                    dataEndRow,
                    productNumberColumnNumber: 1,
                    quantityColumnNumber,
                    m2TotalColumnNumber,
                    helperColumnNumber,
                    visibleLastColumnNumber,
                    productNumberSummaryRows,
                    summaryStartColumn: 3) - 1;

                worksheet.SheetView.FreezeRows(headerRow);
                worksheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
                worksheet.PageSetup.SetRowsToRepeatAtTop(1, headerRow);
                worksheet.PageSetup.PaperSize = XLPaperSize.A5Paper;
                ApplyNarrowExcelMargins(worksheet.PageSetup);
                worksheet.PageSetup.PagesWide = 1;
                worksheet.PageSetup.PrintAreas.Add($"A1:{XLHelper.GetColumnLetterFromNumber(visibleLastColumnNumber)}{lastUsedRow}");

                worksheet.Column(1).Width = 15;
                worksheet.Column(2).Width = 24;
                worksheet.Column(priceColumnNumber).Width = 10;
                worksheet.Column(discountColumnNumber).Width = 9;
                if (discountedPriceColumnNumber.HasValue)
                {
                    worksheet.Column(discountedPriceColumnNumber.Value).Width = 10;
                }
                worksheet.Column(widthColumnNumber).Width = 8;
                worksheet.Column(sizeSeparatorColumnNumber).Width = 4;
                worksheet.Column(lengthColumnNumber).Width = 8;
                worksheet.Column(quantityColumnNumber).Width = 10;
                worksheet.Column(m2PerUnitColumnNumber).Width = 9;
                worksheet.Column(m2TotalColumnNumber).Width = 11;
                worksheet.Column(amountColumnNumber).Width = 12;
                worksheet.Column(helperColumnNumber).Hide();
                worksheet.Rows(1, lastUsedRow).AdjustToContents();

                using var stream = new MemoryStream();
                ExcelColumnSizing.FitVisibleColumns(workbook, preserveConfiguredMinimumWidths: false);
                workbook.SaveAs(stream);
                var fileName = await BuildSaleExportFileNameAsync(
                    custName,
                    saleTime,
                    model.Select(item => item.Warehouse),
                    "Faktura",
                    "xlsx",
                    isSeparatedSale);

                return File(
                    stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating Excel receipt for customer {Customer}.", custName);
                return StatusCode(500, "An error occurred while generating the Excel receipt.");
            }
        }

        private async Task<string> BuildSaleExportFileNameAsync(
            string? buyerName,
            DateTime? saleTime,
            IEnumerable<string?> warehouseValues,
            string documentType,
            string extension,
            bool isSeparatedSale)
        {
            var saleSequence = isSeparatedSale
                ? await GetDailySaleSequenceAsync(buyerName, saleTime)
                : null;
            var sequenceSegment = isSeparatedSale
                ? $" - #{saleSequence ?? 1}"
                : string.Empty;
            var dateSegment = saleTime?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture) ?? "Bez-datuma";
            var fileName = string.Join(
                " - ",
                SanitizeExportFileNameComponent(buyerName, "Kupac"),
                dateSegment,
                GetWarehouseFileNameSegment(warehouseValues),
                SanitizeExportFileNameComponent(documentType, "Izvoz"));

            fileName += sequenceSegment;
            if (fileName.Length > 180)
            {
                fileName = fileName[..180].TrimEnd();
            }

            return $"{fileName}.{extension.TrimStart('.')}";
        }

        private static string BuildDetailsExportHeadingRight(DetailsPdfRequest request)
        {
            var isM2LikeRows = Enumerable.Range(0, request.Data?.Count ?? 0)
                .Select(rowIndex => IsM2LikeDetailsExportRow(request, rowIndex));
            var actualSaleSummary = BuildSaleExportScopeSummary(request.RowWarehouseValues, isM2LikeRows);

            return string.IsNullOrWhiteSpace(request.HeadingRight)
                ? actualSaleSummary
                : string.IsNullOrWhiteSpace(actualSaleSummary)
                    ? request.HeadingRight.Trim()
                    : $"{request.HeadingRight.Trim()} | {actualSaleSummary}";
        }

        private static string BuildSaleExportScopeSummary(
            IEnumerable<string?>? warehouseValues,
            IEnumerable<bool>? isM2LikeValues)
        {
            var warehouses = warehouseValues?
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim())
                .ToList() ?? [];
            var displayedWarehouses = new List<string>();

            if (warehouses.Any(value => string.Equals(value, Tepih.KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase)))
            {
                displayedWarehouses.Add(Tepih.KasmirWarehouseValue);
            }

            if (warehouses.Any(value => string.Equals(value, Tepih.NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase)))
            {
                displayedWarehouses.Add(Tepih.NagradaWarehouseValue);
            }

            // Preserve any historic warehouse value instead of mislabelling it as one of the two known warehouses.
            displayedWarehouses.AddRange(warehouses
                .Where(value =>
                    !string.Equals(value, Tepih.KasmirWarehouseValue, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(value, Tepih.NagradaWarehouseValue, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase));

            var types = isM2LikeValues?.ToList() ?? [];
            var displayedTypes = new List<string>();
            if (types.Any(isM2Like => !isM2Like))
            {
                displayedTypes.Add(Inventar.Resources.Resource.ResourceManager.GetString("Unit") ?? "unit");
            }

            if (types.Any(isM2Like => isM2Like))
            {
                displayedTypes.Add("m2");
            }

            var warehouseLabel = Inventar.Resources.Resource.ResourceManager.GetString("Warehouse") ?? "Warehouse";
            var warehouseSummary = $"{warehouseLabel}: {string.Join(" & ", displayedWarehouses)}";

            return displayedTypes.Count == 0
                ? warehouseSummary
                : $"{warehouseSummary} | {string.Join(" & ", displayedTypes)}";
        }

        private async Task<int?> GetDailySaleSequenceAsync(string? buyerName, DateTime? saleTime)
        {
            if (string.IsNullOrWhiteSpace(buyerName) || !saleTime.HasValue)
            {
                return null;
            }

            var dayStart = saleTime.Value.Date;
            var nextDay = dayStart.AddDays(1);
            var saleTimes = await _context.Prodaje
                .AsNoTracking()
                .Where(sale =>
                    sale.Disabled != true &&
                    sale.CustomerFullName == buyerName &&
                    sale.VrijemeProdaje >= dayStart &&
                    sale.VrijemeProdaje < nextDay)
                .Select(sale => sale.VrijemeProdaje)
                .Distinct()
                .OrderBy(time => time)
                .ToListAsync();
            var sequenceIndex = saleTimes.FindIndex(time => time == saleTime.Value);

            return sequenceIndex >= 0 ? sequenceIndex + 1 : null;
        }

        private static string GetWarehouseFileNameSegment(IEnumerable<string?> warehouseValues)
        {
            var values = warehouseValues ?? Enumerable.Empty<string?>();
            var hasKasmir = values.Any(value => string.Equals(
                value?.Trim(),
                Tepih.KasmirWarehouseValue,
                StringComparison.OrdinalIgnoreCase));
            var hasNagrada = values.Any(value => string.Equals(
                value?.Trim(),
                Tepih.NagradaWarehouseValue,
                StringComparison.OrdinalIgnoreCase));

            if (hasKasmir && hasNagrada)
            {
                return $"{Tepih.KasmirWarehouseValue} + {Tepih.NagradaWarehouseValue}";
            }

            if (hasKasmir)
            {
                return Tepih.KasmirWarehouseValue;
            }

            return hasNagrada ? Tepih.NagradaWarehouseValue : "Bez magacina";
        }

        private static string SanitizeExportFileNameComponent(string? value, string fallback)
        {
            var sanitized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

            foreach (var invalidCharacter in Path.GetInvalidFileNameChars())
            {
                sanitized = sanitized.Replace(invalidCharacter, '_');
            }

            return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
        }

        private static List<ReceiptWithSellerViewModel> BuildReceiptWithSellerRows(IEnumerable<SaleDetailsViewModel> model)
        {
            return model
                .GroupBy(sale => new
                {
                    sale.Name,
                    sale.Length,
                    sale.Width,
                    sale.M2PerUnit,
                    sale.ProductNumber,
                    sale.Price,
                    sale.Rabat,
                    sale.Seller,
                    sale.PerM2,
                    sale.PoMjeri
                })
                .Select(groupedSales => new ReceiptWithSellerViewModel
                {
                    ProductNumber = groupedSales.Key.ProductNumber,
                    Name = groupedSales.Key.Name,
                    Price = groupedSales.Average(sale => sale.Price),
                    Width = groupedSales.Key.Width,
                    Length = groupedSales.Key.Length,
                    Size = $"{groupedSales.Key.Width}X{groupedSales.Key.Length}",
                    M2PerUnit = groupedSales.Key.M2PerUnit,
                    M2Total = groupedSales.Any(sale => sale.M2Total.HasValue)
                        ? groupedSales.Sum(sale => sale.M2Total ?? 0m)
                        : null,
                    Quantity = groupedSales.Sum(sale => sale.Quantity),
                    PriceTotal = groupedSales.Sum(sale => sale.PriceTotal),
                    Seller = groupedSales.Key.Seller,
                    Rabat = (decimal?)groupedSales.Average(sale => sale.Rabat),
                    PerM2 = groupedSales.Key.PerM2,
                    PoMjeri = groupedSales.Key.PoMjeri
                })
                .OrderBy(item => QuantitySplitHelper.IsM2Like(item.PerM2, item.PoMjeri) || item.M2PerUnit.HasValue ? 0 : 1)
                .ThenBy(item => item.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.ProductNumber ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Size ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private Cell CreateCenteredCell(string text, Color? fontColor = null)
        {
            var paragraph = new iText.Layout.Element.Paragraph(text);
            if (fontColor != null)
            {
                paragraph.SetFontColor(fontColor);
            }

            return new Cell()
                .Add(paragraph)
                    .SetTextAlignment(TextAlignment.CENTER)
                    .SetVerticalAlignment(VerticalAlignment.MIDDLE)
                    .SetPadding(1)
                    .SetHeight(10);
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
    }
}
