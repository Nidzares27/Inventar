namespace Inventar.Helpers;

public static class ProductPriceGroupHelper
{
    public static bool IsPerUnit(bool perM2, bool poMjeri) => !perM2 && !poMjeri;

    // A null key keeps the existing shared m2/per-measure group. An empty key is a unit product with no size.
    public static string? GetSizeKey(bool perM2, bool poMjeri, int? width, int? length)
    {
        if (!IsPerUnit(perM2, poMjeri))
        {
            return null;
        }

        return width.HasValue && length.HasValue
            ? $"{width.Value}X{length.Value}"
            : string.Empty;
    }

    public static string? GetDisplaySize(string? sizeKey) =>
        string.IsNullOrWhiteSpace(sizeKey)
            ? null
            : sizeKey.Replace("X", " X ", StringComparison.Ordinal);
}
