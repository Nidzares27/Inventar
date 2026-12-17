using System.Drawing;
using System.Globalization;
using System.IO.Compression;
using ClosedXML.Excel;
using Inventar.Data;
using Inventar.Helpers;
using Inventar.Interfaces;
using Inventar.Models;
using Inventar.Utils;
using Inventar.ViewModels.Inventory;
using Microsoft.EntityFrameworkCore;
using ZXing;
using ZXing.QrCode;

namespace Inventar.Services;

public sealed class BulkProductExcelService
{
    private const int TemplateRowCount = 500;
    private const int MaximumImportRows = 500;
    private const int MaximumCreatedProducts = 1_000;

    private static readonly string[] Headers =
    [
        "Product Number",
        "Name Product",
        "Model",
        "Broader Category",
        "Narrower Category",
        "Shape",
        "Color",
        "Width",
        "Length",
        "Quantity",
        "Price",
        "Warehouse",
        "unit/m2",
        "Description"
    ];

    private static readonly string[] DisplayHeaders =
    [
        "Šifra proizvoda",
        "Ime Roba",
        "Model",
        "Šira kategorija",
        "Uža kategorija",
        "Oblik",
        "Boja",
        "Širina",
        "Dužina",
        "Količina",
        "Cijena",
        "Magacin",
        "Jedinica / m²",
        "Opis (Nije obavezna kolona)"
    ];

    private static readonly IReadOnlyDictionary<string, string> HeaderAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Product Number"] = "Product Number",
            ["Šifra proizvoda"] = "Product Number",
            ["Name Product"] = "Name Product",
            ["Ime Roba"] = "Name Product",
            ["Naziv proizvoda"] = "Name Product",
            ["Model"] = "Model",
            ["Broader Category"] = "Broader Category",
            ["Šira kategorija"] = "Broader Category",
            ["Narrower Category"] = "Narrower Category",
            ["Uža kategorija"] = "Narrower Category",
            ["Shape"] = "Shape",
            ["Oblik"] = "Shape",
            ["Color"] = "Color",
            ["Boja"] = "Color",
            ["Width"] = "Width",
            ["Širina"] = "Width",
            ["Length"] = "Length",
            ["Dužina"] = "Length",
            ["Quantity"] = "Quantity",
            ["Količina"] = "Quantity",
            ["Price"] = "Price",
            ["Cijena"] = "Price",
            ["Warehouse"] = "Warehouse",
            ["Magacin"] = "Warehouse",
            ["unit/m2"] = "unit/m2",
            ["Jedinica / m²"] = "unit/m2",
            ["Description"] = "Description",
            ["Opis"] = "Description",
            ["Opis (Nije obavezna kolona)"] = "Description"
        };

    private readonly ApplicationDbContext _context;
    private readonly IPhotoService _photoService;
    private readonly IQrLabelPdfService _qrLabelPdfService;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<BulkProductExcelService> _logger;

    public BulkProductExcelService(
        ApplicationDbContext context,
        IPhotoService photoService,
        IQrLabelPdfService qrLabelPdfService,
        IWebHostEnvironment environment,
        ILogger<BulkProductExcelService> logger)
    {
        _context = context;
        _photoService = photoService;
        _qrLabelPdfService = qrLabelPdfService;
        _environment = environment;
        _logger = logger;
    }

    public byte[] CreateTemplate()
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Products");
        const string quantityOrM2Header = "Količina / m²";
        const string totalsHeader = "Ukupno";
        var templateDisplayHeaders = DisplayHeaders
            .Concat(new[] { quantityOrM2Header, totalsHeader })
            .ToArray();

        for (var column = 0; column < templateDisplayHeaders.Length; column++)
        {
            worksheet.Cell(1, column + 1).Value = templateDisplayHeaders[column];
        }

        var headerRange = worksheet.Range(1, 1, 1, templateDisplayHeaders.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Font.FontColor = XLColor.White;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("0B6B5C");
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        headerRange.Style.Alignment.WrapText = true;
        headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        worksheet.Row(1).Height = 28;

        const int broaderCategoryColumn = 4;
        const int narrowerCategoryColumn = 5;
        const int shapeColumn = 6;
        const int priceColumn = 11;
        const int warehouseColumn = 12;
        const int productTypeColumn = 13;
        const int descriptionColumn = 14;
        const int quantityOrM2Column = 15;
        const int totalsColumn = 16;
        const int firstDataRow = 2;
        var lastDataRow = TemplateRowCount + 1;
        var widthColumnLetter = XLHelper.GetColumnLetterFromNumber(8);
        var lengthColumnLetter = XLHelper.GetColumnLetterFromNumber(9);
        var quantityColumnLetter = XLHelper.GetColumnLetterFromNumber(10);
        var productTypeColumnLetter = XLHelper.GetColumnLetterFromNumber(productTypeColumn);
        var quantityOrM2ColumnLetter = XLHelper.GetColumnLetterFromNumber(quantityOrM2Column);

        // Visually separate Excel-calculated values from the columns the user fills in.
        worksheet.Cell(1, quantityOrM2Column).Style.Fill.BackgroundColor = XLColor.FromHtml("5B4B8A");
        worksheet.Cell(1, totalsColumn).Style.Fill.BackgroundColor = XLColor.FromHtml("9A5A32");

        worksheet.Cell(firstDataRow, broaderCategoryColumn).Value = "TEPIH";
        worksheet.Cell(firstDataRow, narrowerCategoryColumn).Value = "TEPIH";
        worksheet.Cell(firstDataRow, shapeColumn).Value = "PRAVOUGAONI";
        worksheet.Cell(firstDataRow, priceColumn).Value = 0m;

        var editableRange = worksheet.Range(firstDataRow, 1, lastDataRow, quantityOrM2Column);
        editableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        editableRange.Style.Border.InsideBorder = XLBorderStyleValues.Hair;
        editableRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        editableRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        worksheet.Range(firstDataRow, 8, lastDataRow, 10).Style.NumberFormat.Format = "0";
        worksheet.Range(firstDataRow, priceColumn, lastDataRow, priceColumn).Style.NumberFormat.Format = "0.00";
        worksheet.Range(firstDataRow, descriptionColumn, lastDataRow, descriptionColumn).Style.Alignment.WrapText = true;
        var quantityOrM2Range = worksheet.Range(firstDataRow, quantityOrM2Column, lastDataRow, quantityOrM2Column);
        quantityOrM2Range.Style.NumberFormat.Format = "0.00";
        quantityOrM2Range.Style.Fill.BackgroundColor = XLColor.FromHtml("F3F0FA");
        quantityOrM2Range.AddConditionalFormat()
            .WhenIsTrue($"OR(LOWER(${productTypeColumnLetter}{firstDataRow})=\"po komadu\",UPPER(${productTypeColumnLetter}{firstDataRow})=\"K\")")
            .NumberFormat.Format = "0";

        for (var row = firstDataRow; row <= lastDataRow; row++)
        {
            // Per-unit rows show quantity; per-m2 and per-measure rows show their calculated total area.
            worksheet.Cell(row, quantityOrM2Column).FormulaA1 =
                $"=IF(OR(LOWER(${productTypeColumnLetter}{row})=\"po komadu\",UPPER(${productTypeColumnLetter}{row})=\"K\"),${quantityColumnLetter}{row},IF(OR(${widthColumnLetter}{row}=\"\",${lengthColumnLetter}{row}=\"\",${quantityColumnLetter}{row}=\"\"),\"\",ROUND(${widthColumnLetter}{row}*${lengthColumnLetter}{row}*${quantityColumnLetter}{row}/10000,2)))";
        }

        worksheet.Cell(firstDataRow, totalsColumn).FormulaA1 =
            $"=SUMIF(${productTypeColumnLetter}{firstDataRow}:${productTypeColumnLetter}{lastDataRow},\"po komadu\",${quantityOrM2ColumnLetter}{firstDataRow}:${quantityOrM2ColumnLetter}{lastDataRow})+SUMIF(${productTypeColumnLetter}{firstDataRow}:${productTypeColumnLetter}{lastDataRow},\"K\",${quantityOrM2ColumnLetter}{firstDataRow}:${quantityOrM2ColumnLetter}{lastDataRow})";
        worksheet.Cell(firstDataRow, totalsColumn).Style.NumberFormat.Format = "0 \"kom\"";
        worksheet.Cell(firstDataRow + 1, totalsColumn).FormulaA1 =
            $"=SUMIF(${productTypeColumnLetter}{firstDataRow}:${productTypeColumnLetter}{lastDataRow},\"po m2\",${quantityOrM2ColumnLetter}{firstDataRow}:${quantityOrM2ColumnLetter}{lastDataRow})+SUMIF(${productTypeColumnLetter}{firstDataRow}:${productTypeColumnLetter}{lastDataRow},\"po m²\",${quantityOrM2ColumnLetter}{firstDataRow}:${quantityOrM2ColumnLetter}{lastDataRow})+SUMIF(${productTypeColumnLetter}{firstDataRow}:${productTypeColumnLetter}{lastDataRow},\"po mjeri\",${quantityOrM2ColumnLetter}{firstDataRow}:${quantityOrM2ColumnLetter}{lastDataRow})+SUMIF(${productTypeColumnLetter}{firstDataRow}:${productTypeColumnLetter}{lastDataRow},\"M\",${quantityOrM2ColumnLetter}{firstDataRow}:${quantityOrM2ColumnLetter}{lastDataRow})+SUMIF(${productTypeColumnLetter}{firstDataRow}:${productTypeColumnLetter}{lastDataRow},\"R\",${quantityOrM2ColumnLetter}{firstDataRow}:${quantityOrM2ColumnLetter}{lastDataRow})";
        worksheet.Cell(firstDataRow + 1, totalsColumn).Style.NumberFormat.Format = "0.00 \"m²\"";
        var totalsRange = worksheet.Range(firstDataRow, totalsColumn, firstDataRow + 1, totalsColumn);
        totalsRange.Style.Font.Bold = true;
        totalsRange.Style.Fill.BackgroundColor = XLColor.FromHtml("E2F0D9");
        totalsRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        totalsRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        totalsRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        totalsRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        var calculatedColumnRange = worksheet.Range(1, quantityOrM2Column, lastDataRow, quantityOrM2Column);
        calculatedColumnRange.Style.Border.LeftBorder = XLBorderStyleValues.Medium;
        calculatedColumnRange.Style.Border.LeftBorderColor = XLColor.FromHtml("35254D");

        ApplyListValidation(worksheet.Range(firstDataRow, warehouseColumn, lastDataRow, warehouseColumn), "Kašmir,Nagrada");
        ApplyListValidation(worksheet.Range(firstDataRow, productTypeColumn, lastDataRow, productTypeColumn), "po m2,po komadu,po mjeri");
        ApplyDecimalValidation(worksheet.Range(firstDataRow, 8, lastDataRow, 10));
        ApplyDecimalValidation(worksheet.Range(firstDataRow, priceColumn, lastDataRow, priceColumn));

        worksheet.SheetView.FreezeRows(1);
        worksheet.Columns().AdjustToContents();

        for (var column = 1; column <= templateDisplayHeaders.Length; column++)
        {
            worksheet.Column(column).Width = Math.Min(Math.Max(worksheet.Column(column).Width, templateDisplayHeaders[column - 1].Length + 2), 28);
        }

        worksheet.Column(2).Width = Math.Max(worksheet.Column(2).Width, 24);
        worksheet.Column(4).Width = Math.Max(worksheet.Column(4).Width, 20);
        worksheet.Column(5).Width = Math.Max(worksheet.Column(5).Width, 20);
        worksheet.Column(descriptionColumn).Width = Math.Max(worksheet.Column(descriptionColumn).Width, 28);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public async Task<BulkProductImportPreparation> PrepareAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var validation = ValidateWorkbook(stream);
        if (!validation.Success)
        {
            return BulkProductImportPreparation.Invalid(validation.Errors);
        }

        var existingProducts = await LoadRelevantExistingProductsAsync(validation.Workbook!.Rows, cancellationToken);
        return BulkProductImportPreparation.Valid(BuildConflicts(validation.Workbook.Rows, existingProducts));
    }

    public async Task<BulkProductImportResult> ImportAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        var validation = ValidateWorkbook(stream);
        if (!validation.Success)
        {
            return BulkProductImportResult.Invalid(validation.Errors);
        }

        var existingProducts = await LoadRelevantExistingProductsAsync(validation.Workbook!.Rows, cancellationToken);

        try
        {
            var buildResult = await BuildProductsAsync(validation.Workbook.Rows, existingProducts, cancellationToken);
            var archive = await CreateQrLabelArchiveAsync(buildResult.ProductsForLabels, cancellationToken);

            _context.Tepisi.AddRange(buildResult.ProductsToAdd);
            await _context.SaveChangesAsync(cancellationToken);

            return BulkProductImportResult.Completed(
                archive,
                buildResult.ProductsToAdd.Count,
                buildResult.UpdatedProductCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Bulk product import failed before completing the database save.");
            _context.ChangeTracker.Clear();
            return BulkProductImportResult.Invalid(["The import could not be completed. No products were created."]);
        }
    }

    private static WorkbookValidationResult ValidateWorkbook(Stream stream)
    {
        var parsed = ParseWorkbook(stream);
        var errors = new List<string>(parsed.Errors);
        if (parsed.Rows.Count == 0 && errors.Count == 0)
        {
            errors.Add("The worksheet does not contain any product rows.");
        }

        if (parsed.Rows.Count > MaximumImportRows)
        {
            errors.Add($"The worksheet may contain up to {MaximumImportRows} product rows.");
        }

        if (parsed.Rows.Sum(row => row.ProductType == ProductType.PerMeasure ? row.Quantity : 1) > MaximumCreatedProducts)
        {
            errors.Add($"The import would create more than {MaximumCreatedProducts} products. Split it into smaller files.");
        }

        errors.AddRange(ValidateProductGroupPrices(parsed.Rows));
        return errors.Count == 0
            ? WorkbookValidationResult.Valid(parsed)
            : WorkbookValidationResult.Invalid(errors);
    }

    private static void ApplyListValidation(IXLRange range, string values)
    {
        var validation = range.CreateDataValidation();
        validation.List($"\"{values}\"");
        validation.IgnoreBlanks = true;
        validation.ErrorTitle = "Invalid value";
        validation.ErrorMessage = $"Choose one of: {values}.";
    }

    private static void ApplyDecimalValidation(IXLRange range)
    {
        var validation = range.CreateDataValidation();
        validation.Decimal.EqualOrGreaterThan(0d);
        validation.IgnoreBlanks = true;
        validation.ErrorTitle = "Invalid value";
        validation.ErrorMessage = "Enter a number greater than or equal to zero.";
    }

    private static ParsedWorkbook ParseWorkbook(Stream stream)
    {
        var result = new ParsedWorkbook();
        try
        {
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheets.FirstOrDefault();
            if (worksheet == null)
            {
                result.Errors.Add("The workbook does not contain a worksheet.");
                return result;
            }

            var columns = ResolveHeaderColumns(worksheet, result.Errors);
            if (result.Errors.Count > 0)
            {
                return result;
            }

            var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
            for (var rowNumber = 2; rowNumber <= lastRow; rowNumber++)
            {
                var row = ReadRow(worksheet, columns, rowNumber, result.Errors);
                if (row != null)
                {
                    result.Rows.Add(row);
                }
            }
        }
        catch (Exception ex)
        {
            result.Errors.Add($"The Excel file could not be read: {ex.Message}");
        }

        return result;
    }

    private static Dictionary<string, int> ResolveHeaderColumns(IXLWorksheet worksheet, ICollection<string> errors)
    {
        var headerColumns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (var column = 1; column <= lastColumn; column++)
        {
            var header = worksheet.Cell(1, column).GetString().Trim();
            if (!string.IsNullOrWhiteSpace(header) &&
                HeaderAliases.TryGetValue(header, out var canonicalHeader) &&
                !headerColumns.ContainsKey(canonicalHeader))
            {
                headerColumns.Add(canonicalHeader, column);
            }
        }

        foreach (var header in Headers.Where(header => !string.Equals(header, "Description", StringComparison.OrdinalIgnoreCase)))
        {
            if (!headerColumns.ContainsKey(header))
            {
                errors.Add($"The required '{header}' column is missing.");
            }
        }

        return headerColumns;
    }

    private static BulkProductImportRow? ReadRow(
        IXLWorksheet worksheet,
        IReadOnlyDictionary<string, int> columns,
        int rowNumber,
        ICollection<string> errors)
    {
        string Text(string header) => worksheet.Cell(rowNumber, columns[header]).GetString().Trim();

        var productNumber = NormalizeIdentityCell(Text("Product Number"));
        var name = NormalizeIdentityCell(Text("Name Product"));
        var model = NormalizeIdentityCell(Text("Model"));
        var color = NormalizeIdentityCell(Text("Color"));
        var widthText = Text("Width");
        var lengthText = Text("Length");
        var quantityText = Text("Quantity");
        var priceText = Text("Price");
        var warehouse = Text("Warehouse");
        var typeText = Text("unit/m2");
        var description = columns.TryGetValue("Description", out var descriptionColumn)
            ? TextEncodingHelper.NormalizeInput(worksheet.Cell(rowNumber, descriptionColumn).GetString())
            : null;

        var hasEnteredProductData = new[] { productNumber, name, model, color, widthText, lengthText, quantityText, warehouse, typeText }
            .Any(value => !string.IsNullOrWhiteSpace(value));
        if (!hasEnteredProductData)
        {
            return null;
        }

        var rowErrors = new List<string>();
        Require(productNumber, "Product Number", rowErrors);
        Require(name, "Name Product", rowErrors);
        Require(model, "Model", rowErrors);
        Require(color, "Color", rowErrors);

        var broaderCategory = TextEncodingHelper.NormalizeInput(Text("Broader Category")) ?? string.Empty;
        var narrowerCategory = TextEncodingHelper.NormalizeInput(Text("Narrower Category")) ?? string.Empty;
        Require(broaderCategory, "Broader Category", rowErrors);
        Require(narrowerCategory, "Narrower Category", rowErrors);

        ValidateLength(productNumber, 20, "Product Number", rowErrors);
        ValidateLength(name, 50, "Name Product", rowErrors);
        ValidateLength(model, 30, "Model", rowErrors);
        ValidateLength(color, 40, "Color", rowErrors);
        ValidateLength(broaderCategory, 100, "Broader Category", rowErrors);
        ValidateLength(narrowerCategory, 100, "Narrower Category", rowErrors);

        var shape = TextEncodingHelper.NormalizeInput(Text("Shape")) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(shape))
        {
            shape = Tepih.DefaultShapeValue;
        }
        ValidateLength(shape, 100, "Shape", rowErrors);

        int? width = TryReadOptionalInt(widthText, "Width", rowErrors);
        int? length = TryReadOptionalInt(lengthText, "Length", rowErrors);
        var quantity = TryReadRequiredInt(quantityText, "Quantity", rowErrors);
        var price = TryReadRequiredDecimal(priceText, "Price", rowErrors);

        if (quantity is < 0)
        {
            rowErrors.Add("Quantity must be greater than or equal to zero.");
        }
        if (price is < 0m)
        {
            rowErrors.Add("Price must be greater than or equal to zero.");
        }
        if (width is < 0)
        {
            rowErrors.Add("Width must be greater than or equal to zero.");
        }
        if (length is < 0)
        {
            rowErrors.Add("Length must be greater than or equal to zero.");
        }

        if (!Tepih.TryNormalizeWarehouse(warehouse, out var normalizedWarehouse) || string.IsNullOrWhiteSpace(normalizedWarehouse))
        {
            rowErrors.Add("Warehouse must be Kašmir or Nagrada.");
        }

        var productType = ParseProductType(typeText, rowErrors);
        var isM2Like = productType is ProductType.PerM2 or ProductType.PerMeasure;
        if (isM2Like && (width == null || length == null))
        {
            rowErrors.Add("M and R products must include both Width and Length.");
        }
        if (width.HasValue && length.HasValue && width.Value > length.Value)
        {
            rowErrors.Add("Width cannot be greater than Length.");
        }
        if (productType == ProductType.PerMeasure && quantity is < 1)
        {
            rowErrors.Add("R products must have Quantity of at least 1.");
        }

        if (rowErrors.Count > 0)
        {
            foreach (var error in rowErrors)
            {
                errors.Add($"Row {rowNumber}: {error}");
            }
            return null;
        }

        return new BulkProductImportRow(
            rowNumber,
            productNumber,
            name,
            model,
            broaderCategory,
            narrowerCategory,
            shape,
            color,
            width,
            length,
            quantity!.Value,
            price!.Value,
            normalizedWarehouse!,
            productType!.Value,
            description);
    }

    private static void Require(string value, string fieldName, ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{fieldName} is required.");
        }
    }

    private static string NormalizeIdentityCell(string value)
    {
        return (TextEncodingHelper.NormalizeInput(value) ?? string.Empty).ToUpperInvariant();
    }

    private static void ValidateLength(string value, int maximumLength, string fieldName, ICollection<string> errors)
    {
        if (value.Length > maximumLength)
        {
            errors.Add($"{fieldName} cannot be longer than {maximumLength} characters.");
        }
    }

    private static int? TryReadOptionalInt(string value, string fieldName, ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!TryParseDecimal(value, out var parsed) || parsed != decimal.Truncate(parsed) || parsed > int.MaxValue)
        {
            errors.Add($"{fieldName} must be a whole number.");
            return null;
        }

        return (int)parsed;
    }

    private static int? TryReadRequiredInt(string value, string fieldName, ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{fieldName} is required.");
            return null;
        }

        return TryReadOptionalInt(value, fieldName, errors);
    }

    private static decimal? TryReadRequiredDecimal(string value, string fieldName, ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{fieldName} is required.");
            return null;
        }

        if (!TryParseDecimal(value, out var parsed))
        {
            errors.Add($"{fieldName} must be a valid decimal number.");
            return null;
        }

        return parsed;
    }

    private static bool TryParseDecimal(string value, out decimal parsed)
    {
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed) ||
               decimal.TryParse(value, NumberStyles.Number, CultureInfo.CurrentCulture, out parsed);
    }

    private static ProductType? ParseProductType(string value, ICollection<string> errors)
    {
        return value.Trim().ToUpperInvariant() switch
        {
            "M" => ProductType.PerM2,
            "PO M2" => ProductType.PerM2,
            "PO M²" => ProductType.PerM2,
            "K" => ProductType.PerUnit,
            "PO KOMADU" => ProductType.PerUnit,
            "R" => ProductType.PerMeasure,
            "PO MJERI" => ProductType.PerMeasure,
            _ => AddInvalidProductType(errors)
        };
    }

    private static ProductType? AddInvalidProductType(ICollection<string> errors)
    {
        errors.Add("Jedinica / m² mora biti po m2, po komadu ili po mjeri.");
        return null;
    }

    private static List<string> ValidateProductGroupPrices(IReadOnlyCollection<BulkProductImportRow> rows)
    {
        var errors = new List<string>();
        foreach (var group in rows.GroupBy(ProductGroupKey.From))
        {
            var prices = group
                .Select(row => row.Price)
                .Distinct()
                .ToList();

            if (prices.Count > 1)
            {
                var rowNumbers = string.Join(", ", group.Select(row => row.RowNumber));
                var messageTemplate = Inventar.Resources.Resource.ResourceManager.GetString(
                                          "ExcelImportProductGroupDifferentPrices",
                                          CultureInfo.CurrentUICulture)
                                      ?? "Rows {0} belong to the same product group ({1} / {2}) but contain different prices. Use one price for the whole group.";
                errors.Add(string.Format(
                    CultureInfo.CurrentUICulture,
                    messageTemplate,
                    rowNumbers,
                    group.Key.ProductNumber,
                    group.Key.DisplayName));
            }
        }

        return errors;
    }

    private async Task<List<Tepih>> LoadRelevantExistingProductsAsync(
        IReadOnlyCollection<BulkProductImportRow> rows,
        CancellationToken cancellationToken)
    {
        var importedGroupKeys = rows
            .Select(ProductGroupKey.From)
            .Distinct()
            .ToList();
        var productNumbers = importedGroupKeys.Select(group => group.ProductNumber).Distinct().ToList();
        var productNames = importedGroupKeys.Select(group => group.Name).Distinct().ToList();

        return await _context.Tepisi
            .Where(product =>
                !product.Disabled &&
                !product.CreatedForDirectSale &&
                product.ProductNumber != null &&
                product.Name != null &&
                productNumbers.Contains(product.ProductNumber.ToUpper()) &&
                productNames.Contains(product.Name.ToUpper()))
            .OrderBy(product => product.Id)
            .ToListAsync(cancellationToken);
    }

    private static List<BulkProductImportConflict> BuildConflicts(
        IReadOnlyCollection<BulkProductImportRow> rows,
        IReadOnlyCollection<Tepih> existingProducts)
    {
        var conflicts = new List<BulkProductImportConflict>();
        var existingByGroup = existingProducts
            .GroupBy(ProductGroupKey.From)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var importedGroup in rows.GroupBy(ProductGroupKey.From))
        {
            if (!existingByGroup.TryGetValue(importedGroup.Key, out var matchingProducts))
            {
                continue;
            }

            var excelPrice = importedGroup.First().Price;
            var existingPrice = matchingProducts[0].Price;
            if (existingPrice != excelPrice)
            {
                conflicts.Add(new BulkProductImportConflict(
                    $"{importedGroup.Key.ProductNumber} / {importedGroup.Key.DisplayName}",
                    string.Join(", ", importedGroup.Select(row => row.RowNumber)),
                    [new BulkProductImportPropertyConflict(
                        "Price",
                        FormatPrice(existingPrice),
                        FormatPrice(excelPrice))],
                    RequiresNewProduct: false));
            }
        }

        return conflicts;
    }

    private async Task<BulkProductBuildResult> BuildProductsAsync(
        IReadOnlyCollection<BulkProductImportRow> rows,
        IReadOnlyCollection<Tepih> existingProducts,
        CancellationToken cancellationToken)
    {
        var productsToAdd = new List<Tepih>();
        var productsForLabels = new List<Tepih>();
        var updatedProducts = new HashSet<Tepih>();
        var reservedSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reservedUnIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var createdAt = DateTime.Now.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        var effectiveGroupDefaults = GetEffectiveGroupDefaults(rows, existingProducts);
        var productsByIdentity = existingProducts
            .Where(product => !product.PoMjeri)
            .GroupBy(ProductIdentity.From)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var groupDefaults = effectiveGroupDefaults[ProductGroupKey.From(row)];
            if (row.ProductType != ProductType.PerMeasure &&
                productsByIdentity.TryGetValue(ProductIdentity.From(row), out var matchingProducts) &&
                matchingProducts.Count == 1)
            {
                var existingProduct = matchingProducts[0];
                await UpdateExistingProductAsync(existingProduct, row, reservedSlugs, cancellationToken);
                updatedProducts.Add(existingProduct);
                AddDistinctProduct(productsForLabels, existingProduct);
                continue;
            }

            var productCount = row.ProductType == ProductType.PerMeasure ? row.Quantity : 1;
            for (var index = 0; index < productCount; index++)
            {
                var product = await CreateProductAsync(
                    row,
                    groupDefaults.Price,
                    groupDefaults.GeneralRabat,
                    createdAt,
                    reservedSlugs,
                    reservedUnIds,
                    cancellationToken);
                productsToAdd.Add(product);
                AddDistinctProduct(productsForLabels, product);

                if (row.ProductType != ProductType.PerMeasure)
                {
                    productsByIdentity[ProductIdentity.From(row)] = [product];
                }
            }
        }

        foreach (var product in existingProducts)
        {
            if (!effectiveGroupDefaults.TryGetValue(ProductGroupKey.From(product), out var groupDefaults))
            {
                continue;
            }

            if (product.Price != groupDefaults.Price)
            {
                product.Price = groupDefaults.Price;
                updatedProducts.Add(product);
            }

            if (product.GeneralRabat != groupDefaults.GeneralRabat)
            {
                product.GeneralRabat = groupDefaults.GeneralRabat;
                updatedProducts.Add(product);
            }

            product.OnlinePrice ??= product.Price;
        }

        return new BulkProductBuildResult(productsToAdd, productsForLabels, updatedProducts.Count);
    }

    private async Task<Tepih> CreateProductAsync(
        BulkProductImportRow row,
        decimal price,
        decimal generalRabat,
        string createdAt,
        ISet<string> reservedSlugs,
        ISet<string> reservedUnIds,
        CancellationToken cancellationToken)
    {
        var product = new Tepih
        {
            Name = row.Name,
            ProductNumber = row.ProductNumber,
            Model = row.Model,
            BroaderCategory = ProductCategoryHelper.Normalize(row.BroaderCategory),
            NarrowerCategory = ProductCategoryHelper.Normalize(row.NarrowerCategory),
            Shape = row.Shape,
            Warehouse = row.Warehouse,
            DateTime = createdAt,
            Quantity = row.ProductType == ProductType.PerMeasure ? 1 : row.Quantity,
            Width = row.Width,
            Length = row.Length,
            Color = row.Color,
            Description = row.Description,
            Price = price,
            GeneralRabat = generalRabat,
            OnlinePrice = price,
            PerM2 = row.ProductType != ProductType.PerUnit,
            PoMjeri = row.ProductType == ProductType.PerMeasure,
            Disabled = false,
            IsPublished = false
        };

        NormalizeProductIdentity(product);
        if (product.PoMjeri)
        {
            product.UnID = await GenerateUniqueUnIdAsync(reservedUnIds, cancellationToken);
        }

        product.QRCodeUrl = await GenerateQrCodeUrlAsync(BuildQrCodeData(product), cancellationToken);
        product.Slug = await ProductSlugHelper.GenerateUniqueSlugAsync(
            _context.Tepisi.AsQueryable(),
            product,
            reservedSlugs: reservedSlugs,
            cancellationToken: cancellationToken);
        return product;
    }

    private async Task UpdateExistingProductAsync(
        Tepih product,
        BulkProductImportRow row,
        ISet<string> reservedSlugs,
        CancellationToken cancellationToken)
    {
        product.Quantity += row.Quantity;
        if (ProductCategoryHelper.ShouldUpgradePlaceholder(product.BroaderCategory, row.BroaderCategory))
        {
            product.BroaderCategory = ProductCategoryHelper.Normalize(row.BroaderCategory);
        }

        if (ProductCategoryHelper.ShouldUpgradePlaceholder(product.NarrowerCategory, row.NarrowerCategory))
        {
            product.NarrowerCategory = ProductCategoryHelper.Normalize(row.NarrowerCategory);
        }

        if (string.IsNullOrWhiteSpace(product.Shape) && !string.IsNullOrWhiteSpace(row.Shape))
        {
            product.Shape = row.Shape;
        }

        NormalizeProductIdentity(product);
        product.OnlinePrice ??= product.Price;
        if (string.IsNullOrWhiteSpace(product.QRCodeUrl))
        {
            product.QRCodeUrl = await GenerateQrCodeUrlAsync(BuildQrCodeData(product), cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(product.Slug))
        {
            product.Slug = await ProductSlugHelper.GenerateUniqueSlugAsync(
                _context.Tepisi.AsQueryable(),
                product,
                excludedProductId: product.Id,
                reservedSlugs: reservedSlugs,
                cancellationToken: cancellationToken);
        }
    }

    private static Dictionary<ProductGroupKey, ProductGroupDefaults> GetEffectiveGroupDefaults(
        IReadOnlyCollection<BulkProductImportRow> rows,
        IReadOnlyCollection<Tepih> existingProducts)
    {
        var existingDefaults = existingProducts
            .GroupBy(ProductGroupKey.From)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var source = group.OrderBy(product => product.Id).First();
                    return new ProductGroupDefaults(source.Price, source.GeneralRabat);
                });

        return rows
            .GroupBy(ProductGroupKey.From)
            .ToDictionary(
                group => group.Key,
                group => existingDefaults.TryGetValue(group.Key, out var existingDefault)
                    ? existingDefault
                    : new ProductGroupDefaults(group.First().Price, 0m));
    }

    private static string FormatPrice(decimal price) => $"{price:0.00} €";

    private static void AddDistinctProduct(ICollection<Tepih> products, Tepih product)
    {
        if (!products.Any(existing => ReferenceEquals(existing, product)))
        {
            products.Add(product);
        }
    }

    private async Task<string> GenerateUniqueUnIdAsync(ISet<string> reservedCodes, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var code = PoMjeriHelper.GenerateCandidateUnId();
            if (reservedCodes.Contains(code) || await _context.Tepisi.AnyAsync(product => product.UnID == code, cancellationToken))
            {
                continue;
            }

            reservedCodes.Add(code);
            return code;
        }

        throw new InvalidOperationException("Unable to generate a unique code for a per-measure product.");
    }

    private async Task<string> GenerateQrCodeUrlAsync(string data, CancellationToken cancellationToken)
    {
        var qrCodeWriter = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions
            {
                Height = 250,
                Width = 250,
                Margin = 1,
                CharacterSet = "UTF-8"
            }
        };

        var pixelData = qrCodeWriter.Write(data);
        using var bitmap = new Bitmap(pixelData.Width, pixelData.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var bitmapData = bitmap.LockBits(
            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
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
        var bytes = stream.ToArray();
        var fileName = $"{Guid.NewGuid():N}.png";

        try
        {
            using var uploadStream = new MemoryStream(bytes);
            var uploadResult = await _photoService.UploadToCloudinary(fileName, uploadStream, "TepisiQRCodes");
            if (uploadResult.SecureUrl != null && uploadResult.StatusCode == System.Net.HttpStatusCode.OK)
            {
                return uploadResult.SecureUrl.ToString();
            }

            _logger.LogWarning("QR code upload returned an unexpected response for file {FileName}.", fileName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "QR code upload failed for file {FileName}. Falling back to local storage.", fileName);
        }

        if (string.IsNullOrWhiteSpace(_environment.WebRootPath))
        {
            throw new InvalidOperationException("QR code save failed: web root path is not configured.");
        }

        var directoryPath = QrCodeStorageHelper.EnsureLocalDirectory(_environment.WebRootPath);
        var filePath = Path.Combine(directoryPath, fileName);
        await File.WriteAllBytesAsync(filePath, bytes, cancellationToken);
        return QrCodeStorageHelper.BuildLocalUrl(fileName);
    }

    private async Task<byte[]> CreateQrLabelArchiveAsync(IReadOnlyCollection<Tepih> products, CancellationToken cancellationToken)
    {
        using var archiveStream = new MemoryStream();
        using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var product in products)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var labelBytes = await _qrLabelPdfService.GenerateAsync([product], cancellationToken);
                var folder = $"{SanitizePathPart(BuildSizeFolder(product))}/{SanitizePathPart(product.Color)}";
                var entryName = GetUniqueEntryName(folder, _qrLabelPdfService.GetFileName(product), usedEntryNames);
                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(labelBytes, cancellationToken);
            }
        }

        return archiveStream.ToArray();
    }

    private static string BuildSizeFolder(Tepih product)
    {
        return product.Width.HasValue && product.Length.HasValue
            ? $"{product.Width.Value}x{product.Length.Value}"
            : "NO SIZE";
    }

    private static string GetUniqueEntryName(string folder, string fileName, ISet<string> usedNames)
    {
        var path = $"{folder}/{fileName}";
        if (usedNames.Add(path))
        {
            return path;
        }

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var suffix = 2; ; suffix++)
        {
            path = $"{folder}/{baseName}-{suffix}{extension}";
            if (usedNames.Add(path))
            {
                return path;
            }
        }
    }

    private static string SanitizePathPart(string? value)
    {
        var result = string.IsNullOrWhiteSpace(value) ? "UNSPECIFIED" : value.Trim();
        foreach (var invalidCharacter in Path.GetInvalidFileNameChars().Concat(['/', '\\']))
        {
            result = result.Replace(invalidCharacter, '_');
        }

        return result.Trim().Trim('.') is { Length: > 0 } sanitized ? sanitized : "UNSPECIFIED";
    }

    private static string BuildQrCodeData(Tepih product)
    {
        var baseData = $"{product.Name}/{product.Model}/{product.ProductNumber}/{product.Width}/{product.Length}/{product.Color}/{product.PerM2}";
        return product.PoMjeri && !string.IsNullOrWhiteSpace(product.UnID)
            ? $"{baseData}/{product.UnID}"
            : baseData;
    }

    private static void NormalizeProductIdentity(Tepih product)
    {
        product.Name = (TextEncodingHelper.NormalizeInput(product.Name) ?? string.Empty).ToUpperInvariant();
        product.Model = (TextEncodingHelper.NormalizeInput(product.Model) ?? string.Empty).ToUpperInvariant();
        product.ProductNumber = (TextEncodingHelper.NormalizeInput(product.ProductNumber) ?? string.Empty).ToUpperInvariant();
        product.Color = (TextEncodingHelper.NormalizeInput(product.Color) ?? string.Empty).ToUpperInvariant();
    }

    private sealed class ParsedWorkbook
    {
        public List<BulkProductImportRow> Rows { get; } = [];
        public List<string> Errors { get; } = [];
    }

    private sealed record WorkbookValidationResult(
        bool Success,
        ParsedWorkbook? Workbook,
        IReadOnlyList<string> Errors)
    {
        public static WorkbookValidationResult Valid(ParsedWorkbook workbook) => new(true, workbook, []);

        public static WorkbookValidationResult Invalid(IReadOnlyList<string> errors) => new(false, null, errors);
    }

    private sealed record BulkProductImportRow(
        int RowNumber,
        string ProductNumber,
        string Name,
        string Model,
        string BroaderCategory,
        string NarrowerCategory,
        string Shape,
        string Color,
        int? Width,
        int? Length,
        int Quantity,
        decimal Price,
        string Warehouse,
        ProductType ProductType,
        string? Description);

    private sealed record BulkProductBuildResult(
        List<Tepih> ProductsToAdd,
        List<Tepih> ProductsForLabels,
        int UpdatedProductCount);

    private readonly record struct ProductGroupDefaults(decimal Price, decimal GeneralRabat);

    private readonly record struct ProductGroupKey(string ProductNumber, string Name, string? ProductSize)
    {
        public string DisplayName => ProductPriceGroupHelper.GetDisplaySize(ProductSize) is { } size
            ? $"{Name} ({size})"
            : Name;

        public static ProductGroupKey From(BulkProductImportRow row)
        {
            return new ProductGroupKey(
                NormalizeGroupText(row.ProductNumber),
                NormalizeGroupText(row.Name),
                ProductPriceGroupHelper.GetSizeKey(
                    row.ProductType != ProductType.PerUnit,
                    row.ProductType == ProductType.PerMeasure,
                    row.Width,
                    row.Length));
        }

        public static ProductGroupKey From(Tepih product)
        {
            return new ProductGroupKey(
                NormalizeGroupText(product.ProductNumber),
                NormalizeGroupText(product.Name),
                ProductPriceGroupHelper.GetSizeKey(
                    product.PerM2,
                    product.PoMjeri,
                    product.Width,
                    product.Length));
        }

        private static string NormalizeGroupText(string? value)
        {
            return (TextEncodingHelper.NormalizeInput(value) ?? string.Empty).ToUpperInvariant();
        }
    }

    private readonly record struct ProductIdentity(
        string ProductNumber,
        string Name,
        string Model,
        int? Width,
        int? Length,
        string Color,
        string Shape,
        string Warehouse,
        bool PerM2)
    {
        public static ProductIdentity From(BulkProductImportRow row)
        {
            return new ProductIdentity(
                NormalizeIdentityText(row.ProductNumber),
                NormalizeIdentityText(row.Name),
                NormalizeIdentityText(row.Model),
                row.Width,
                row.Length,
                NormalizeIdentityText(row.Color),
                NormalizeIdentityText(row.Shape),
                NormalizeIdentityText(row.Warehouse),
                row.ProductType == ProductType.PerM2);
        }

        public static ProductIdentity From(Tepih product)
        {
            return new ProductIdentity(
                NormalizeIdentityText(product.ProductNumber),
                NormalizeIdentityText(product.Name),
                NormalizeIdentityText(product.Model),
                product.Width,
                product.Length,
                NormalizeIdentityText(product.Color),
                NormalizeIdentityText(product.Shape ?? Tepih.DefaultShapeValue),
                NormalizeIdentityText(product.Warehouse),
                product.PerM2);
        }

        private static string NormalizeIdentityText(string? value)
        {
            return (TextEncodingHelper.NormalizeInput(value) ?? string.Empty).ToUpperInvariant();
        }
    }

    private enum ProductType
    {
        PerM2,
        PerUnit,
        PerMeasure
    }
}

public sealed record BulkProductImportResult(
    bool Success,
    byte[]? Archive,
    int CreatedProductCount,
    int UpdatedProductCount,
    IReadOnlyList<string> Errors)
{
    public static BulkProductImportResult Completed(byte[] archive, int createdCount, int updatedCount) =>
        new(true, archive, createdCount, updatedCount, []);

    public static BulkProductImportResult Invalid(IReadOnlyList<string> errors) => new(false, null, 0, 0, errors);
}
