using System.Net;
using Inventar.Resources;

namespace Inventar.Utils
{
    public static class QuantitySplitHelper
    {
        public static bool IsM2Like(bool perM2, bool poMjeri = false) => perM2 || poMjeri;

        public static string FormatDisplayHtml(int totalQuantity, int totalQuantityPerM2, int totalQuantityPerUnit)
        {
            if (totalQuantityPerM2 > 0 && totalQuantityPerUnit > 0)
            {
                return $"{totalQuantity} (<span class=\"inventory-report-quantity--m2\">{totalQuantityPerM2}</span>+{totalQuantityPerUnit})";
            }

            if (totalQuantityPerM2 > 0)
            {
                return $"<span class=\"inventory-report-quantity--m2\">{totalQuantity}</span>";
            }

            return WebUtility.HtmlEncode(totalQuantity.ToString());
        }

        public static string FormatDisplayText(int totalQuantity, int totalQuantityPerM2, int totalQuantityPerUnit)
        {
            if (totalQuantityPerM2 > 0 && totalQuantityPerUnit > 0)
            {
                return $"{totalQuantity} ({totalQuantityPerM2}+{totalQuantityPerUnit})";
            }

            return totalQuantity.ToString();
        }

        public static string FormatGrandTotalHtml(int totalQuantityPerM2, int totalQuantityPerUnit)
        {
            return $"<span class=\"inventory-report-quantity--m2\">{WebUtility.HtmlEncode(Resource.PerM2)}: {totalQuantityPerM2}</span> | {WebUtility.HtmlEncode(Resource.PerUnit)}: {totalQuantityPerUnit}";
        }

        public static string FormatGrandTotalText(int totalQuantityPerM2, int totalQuantityPerUnit)
        {
            return $"{Resource.PerM2}: {totalQuantityPerM2} | {Resource.PerUnit}: {totalQuantityPerUnit}";
        }
    }
}
