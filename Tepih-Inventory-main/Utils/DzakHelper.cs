using Inventar.Models;

namespace Inventar.Utils
{
    public static class DzakHelper
    {
        public static int CalculateUnits(Dzak? dzak)
        {
            if (dzak == null || dzak.Sacks <= 0 || dzak.Quantity <= 0)
            {
                return 0;
            }

            return dzak.Sacks * dzak.Quantity;
        }

        public static int CalculateUnits(IEnumerable<Dzak>? dzaks)
        {
            return dzaks?.Sum(CalculateUnits) ?? 0;
        }

        public static int CalculateTotalSacks(IEnumerable<Dzak>? dzaks)
        {
            return dzaks?
                .Where(dzak => dzak.Sacks > 0 && dzak.Quantity > 0)
                .Sum(dzak => dzak.Sacks) ?? 0;
        }

        public static int CalculateEffectiveQuantity(int baseQuantity, IEnumerable<Dzak>? dzaks)
        {
            return baseQuantity + CalculateUnits(dzaks);
        }

        public static string FormatIndexQuantity(int baseQuantity, IEnumerable<Dzak>? dzaks)
        {
            var dzakUnits = CalculateUnits(dzaks);
            if (dzakUnits <= 0)
            {
                return baseQuantity.ToString();
            }

            var effectiveQuantity = baseQuantity + dzakUnits;
            return $"{effectiveQuantity} = {baseQuantity} + ({dzakUnits})";
        }

        public static IReadOnlyList<string> BuildDetailsQuantityLines(int baseQuantity, IEnumerable<Dzak>? dzaks)
        {
            var materializedDzaks = dzaks?
                .Where(dzak => dzak.Sacks > 0 && dzak.Quantity > 0)
                .OrderByDescending(dzak => dzak.Quantity)
                .ThenByDescending(dzak => dzak.Sacks)
                .ToList() ?? new List<Dzak>();

            if (materializedDzaks.Count == 0)
            {
                return new[] { baseQuantity.ToString() };
            }

            var totalDzakUnits = CalculateUnits(materializedDzaks);
            var lines = new List<string>
            {
                $"{baseQuantity + totalDzakUnits} = {baseQuantity}"
            };

            foreach (var dzak in materializedDzaks)
            {
                lines.Add($"+ {CalculateUnits(dzak)} ({dzak.Sacks} x {dzak.Quantity})");
            }

            return lines;
        }

        public static IReadOnlyList<(int Sacks, int Quantity)> BuildRemainingParts(int sackQuantity, int remainingUnits)
        {
            var parts = new List<(int Sacks, int Quantity)>();
            if (sackQuantity <= 0 || remainingUnits <= 0)
            {
                return parts;
            }

            var fullSacks = remainingUnits / sackQuantity;
            var remainder = remainingUnits % sackQuantity;

            if (fullSacks > 0)
            {
                parts.Add((fullSacks, sackQuantity));
            }

            if (remainder > 0)
            {
                parts.Add((1, remainder));
            }

            return parts;
        }
    }
}
