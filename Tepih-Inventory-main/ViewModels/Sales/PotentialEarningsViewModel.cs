using Inventar.Utils;

namespace Inventar.ViewModels.Sales
{
    public class PotentialEarningsViewModel
    {
        public DateOnly StartDate { get; init; }
        public DateOnly EndDate { get; init; }
        public bool IsSubmitted { get; init; }
        public bool IncludeKasmir { get; init; }
        public bool IncludeNagrada { get; init; }
        public bool IncludeUnit { get; init; }
        public bool IncludeM2 { get; init; }
        public int TotalQuantity { get; init; }
        public int TotalQuantityPerM2 { get; init; }
        public int TotalQuantityPerUnit { get; init; }
        public decimal TotalM2 { get; init; }
        public decimal ActualEarnings { get; init; }
        public decimal PossibleEarnings { get; init; }

        public decimal EarningsDifference => DecimalPrecision.Round(PossibleEarnings - ActualEarnings);
        public bool HasSales { get; init; }
    }
}
