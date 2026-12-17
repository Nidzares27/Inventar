using Inventar.Interfaces;
using Inventar.Models;
using Inventar.Utils;
using iText.IO.Font;
using iText.IO.Image;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Borders;
using iText.Layout.Element;
using iText.Layout.Properties;

namespace Inventar.Services;

public sealed class QrLabelPdfService : IQrLabelPdfService
{
    private readonly HttpClient _httpClient;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<QrLabelPdfService> _logger;

    public QrLabelPdfService(
        HttpClient httpClient,
        IWebHostEnvironment environment,
        ILogger<QrLabelPdfService> logger)
    {
        _httpClient = httpClient;
        _environment = environment;
        _logger = logger;
    }

    public async Task<byte[]> GenerateAsync(IReadOnlyCollection<Tepih> products, CancellationToken cancellationToken = default)
    {
        if (products.Count == 0)
        {
            throw new InvalidOperationException("At least one product is required to generate QR labels.");
        }

        using var memoryStream = new MemoryStream();

        float MmToPt(float mm) => mm * 2.8346457f;

        var labelHalfHeight = MmToPt(40);
        var standardPageSize = new PageSize(MmToPt(80), labelHalfHeight);
        var descriptionPageSize = new PageSize(MmToPt(80), MmToPt(80));
        using var writer = new PdfWriter(memoryStream);
        using var pdf = new PdfDocument(writer);
        pdf.SetDefaultPageSize(standardPageSize);

        using var document = new Document(pdf);
        document.SetMargins(3, 4, 3, 4);

        var fontPath = System.IO.Path.Combine(_environment.WebRootPath, "fonts", "arial.ttf");
        if (!File.Exists(fontPath))
        {
            _logger.LogError("Font file missing at {Path}", fontPath);
            throw new FileNotFoundException("Font file not found.", fontPath);
        }

        var font = PdfFontFactory.CreateFont(
            fontPath,
            PdfEncodings.IDENTITY_H,
            PdfFontFactory.EmbeddingStrategy.PREFER_EMBEDDED);
        document.SetFont(font);

        var orderedProducts = products.OrderBy(product => product.Id).ToList();
        for (var index = 0; index < orderedProducts.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var product = orderedProducts[index];
            var hasDescription = !string.IsNullOrWhiteSpace(product.Description);

            // Each label can use its own paper height within the same PDF.
            pdf.SetDefaultPageSize(hasDescription ? descriptionPageSize : standardPageSize);
            if (index > 0)
            {
                document.Add(new AreaBreak(AreaBreakType.NEXT_PAGE));
            }

            if (string.IsNullOrWhiteSpace(product.QRCodeUrl))
            {
                throw new InvalidOperationException($"QR code URL is missing for product {product.Id}.");
            }

            var imageBytes = await LoadQrCodeBytesAsync(product, cancellationToken);
            var labelTable = new Table(UnitValue.CreatePercentArray([55, 45]))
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

            var labelLines = BuildLabelLines(product);
            var sizeLine = BuildSizeLine(product);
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

                AppendLabelLine(paragraph, labelLines[lineIndex], labelFontSize, valueFontSize);
                textCell.Add(paragraph);
            }

            var image = new Image(ImageDataFactory.Create(imageBytes))
                .ScaleToFit(MmToPt(31.5f), MmToPt(31.5f))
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

            if (hasDescription)
            {
                // Reserve the physical top 40 mm for the unchanged QR label layout.
                var labelSection = new Div()
                    .SetHeight(labelHalfHeight - document.GetTopMargin())
                    .SetMargin(0)
                    .SetPadding(0)
                    .SetBorder(Border.NO_BORDER)
                    .Add(labelTable);

                var descriptionSection = new Div()
                    .SetMargin(0)
                    .SetPaddingTop(4.5f)
                    .SetPaddingRight(8.0f)
                    .SetPaddingBottom(0)
                    .SetPaddingLeft(8.0f)
                    .SetBorder(Border.NO_BORDER)
                    .Add(new Paragraph(product.Description!.Trim())
                        .SetMargin(0)
                        .SetFontSize(11.0f)
                        .SetMultipliedLeading(1.18f)
                        .SetTextAlignment(TextAlignment.LEFT));

                document.Add(labelSection);
                document.Add(descriptionSection);
            }
            else
            {
                document.Add(labelTable);
            }
        }

        document.Close();
        return memoryStream.ToArray();
    }

    public string GetFileName(Tepih product) => GetFileName(BuildDescription(product));

    public string GetFileName(string labelText)
    {
        const string fallbackFileName = "QRCodeLabel";
        var sanitized = string.IsNullOrWhiteSpace(labelText) ? fallbackFileName : labelText.Trim();
        sanitized = sanitized.Replace("/", "#", StringComparison.Ordinal).Replace("\\", "#", StringComparison.Ordinal);

        foreach (var invalidChar in System.IO.Path.GetInvalidFileNameChars())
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

    private async Task<byte[]> LoadQrCodeBytesAsync(Tepih product, CancellationToken cancellationToken)
    {
        if (QrCodeStorageHelper.TryMapLocalUrlToFilePath(_environment.WebRootPath, product.QRCodeUrl, out var localFilePath))
        {
            if (!File.Exists(localFilePath))
            {
                throw new InvalidOperationException($"Local QR code image is missing for product {product.Id}.");
            }

            return await File.ReadAllBytesAsync(localFilePath, cancellationToken);
        }

        using var response = await _httpClient.GetAsync(product.QRCodeUrl, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Could not retrieve the QR code image for product {product.Id}.");
        }

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private static string BuildDescription(Tepih product)
    {
        return $"{product.Name.ToUpper().Trim()}/{product.Model.ToUpper().Trim()}/" +
               $"{product.Width?.ToString("0.##")}/{product.Length?.ToString("0.##")}/" +
               $"{product.Color.ToUpper().Trim()}" +
               (string.IsNullOrWhiteSpace(product.UnID) ? string.Empty : $"/{product.UnID}");
    }

    private static List<string> BuildLabelLines(Tepih product)
    {
        var lines = new List<string>();
        void AddIfPresent(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add(value.Trim().ToUpperInvariant());
            }
        }

        AddIfPresent(product.Name);
        if (!string.IsNullOrWhiteSpace(product.Model))
        {
            lines.Add($"Model: {product.Model.Trim().ToUpperInvariant()}");
        }

        var sizeLine = BuildSizeLine(product);
        if (!string.IsNullOrWhiteSpace(sizeLine))
        {
            lines.Add(sizeLine);
        }

        AddIfPresent(product.Color);
        if (!string.IsNullOrWhiteSpace(product.UnID))
        {
            lines.Add($"UnID: {product.UnID.Trim().ToUpperInvariant()}");
        }

        return lines;
    }

    private static string BuildSizeLine(Tepih product)
    {
        var width = product.Width?.ToString("0.##");
        var length = product.Length?.ToString("0.##");
        if (!string.IsNullOrWhiteSpace(width) && !string.IsNullOrWhiteSpace(length))
        {
            return $"{width} X {length}";
        }

        return string.IsNullOrWhiteSpace(width) ? length ?? string.Empty : width;
    }

    private static void AppendLabelLine(Paragraph paragraph, string line, float labelFontSize, float valueFontSize)
    {
        var separatorIndex = line.IndexOf(':');
        if (separatorIndex <= -1)
        {
            paragraph.Add(new Text(line).SetFontSize(valueFontSize).SimulateBold());
            return;
        }

        var label = line[..(separatorIndex + 1)];
        var value = line[(separatorIndex + 1)..].TrimStart();
        paragraph.Add(new Text(label).SetFontSize(labelFontSize));
        if (!string.IsNullOrWhiteSpace(value))
        {
            paragraph.Add(new Text($" {value}").SetFontSize(valueFontSize).SimulateBold());
        }
    }
}
