namespace Inventar.Utils
{
    public static class InventoryPricingHelper
    {
        public static decimal CalculateLineTotal(bool perM2, bool poMjeri, decimal rate, int? width, int? length, int quantity)
        {
            var normalizedQuantity = Math.Max(quantity, 0);
            if (normalizedQuantity == 0)
            {
                return 0m;
            }

            // Exported spreadsheets receive this same two-decimal rate, so use it as
            // the calculation input as well instead of retaining hidden precision.
            var normalizedRate = DecimalPrecision.Round(rate);

            decimal baseAmount;
            if (poMjeri)
            {
                baseAmount = normalizedRate * CalculatePoMjeriLengthFactor(length) * normalizedQuantity;
            }
            else if (perM2)
            {
                baseAmount = normalizedRate * (PoMjeriHelper.CalculateM2Total(true, width, length, normalizedQuantity) ?? 0m);
            }
            else
            {
                baseAmount = normalizedRate * normalizedQuantity;
            }

            return DecimalPrecision.Round(baseAmount);
        }

        public static decimal ApplyDiscount(decimal amount, decimal? rabat)
        {
            if (!rabat.HasValue || rabat.Value <= 0)
            {
                return DecimalPrecision.Round(amount);
            }

            return DecimalPrecision.Round(amount - ((decimal)rabat.Value / 100m * amount));
        }

        public static decimal CalculateDiscountedLineTotal(
            bool perM2,
            bool poMjeri,
            decimal rate,
            int? width,
            int? length,
            int quantity,
            decimal? rabat)
        {
            return ApplyDiscount(CalculateLineTotal(perM2, poMjeri, rate, width, length, quantity), rabat);
        }

        public static decimal CalculatePoMjeriLengthFactor(int? length)
        {
            var normalizedLength = Math.Max(length ?? 100, 100);
            return normalizedLength / 100m;
        }
    }
}
