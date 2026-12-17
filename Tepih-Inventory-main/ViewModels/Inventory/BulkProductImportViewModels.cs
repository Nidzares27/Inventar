namespace Inventar.ViewModels.Inventory;

public sealed class BulkProductImportResolutionViewModel
{
    public string? Token { get; set; }
}

public sealed record BulkProductImportPropertyConflict(
    string PropertyName,
    string ExistingValue,
    string ExcelValue);

public sealed record BulkProductImportConflict(
    string ProductDescription,
    string AffectedRows,
    IReadOnlyList<BulkProductImportPropertyConflict> Differences,
    bool RequiresNewProduct);

public sealed record BulkProductImportPreparation(
    bool Success,
    IReadOnlyList<string> Errors,
    IReadOnlyList<BulkProductImportConflict> Conflicts)
{
    public static BulkProductImportPreparation Valid(IReadOnlyList<BulkProductImportConflict> conflicts) =>
        new(true, [], conflicts);

    public static BulkProductImportPreparation Invalid(IReadOnlyList<string> errors) =>
        new(false, errors, []);
}
