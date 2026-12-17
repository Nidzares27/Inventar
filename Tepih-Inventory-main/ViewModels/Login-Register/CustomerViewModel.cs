namespace Inventar.ViewModels.Login_Register
{
    public sealed class CustomerViewModel
    {
        public string FullName { get; init; } = string.Empty;
        public string ActiveTab { get; init; } = "parameters";
        public IReadOnlyList<CustomerDailyParameterViewModel> DailySales { get; init; } = Array.Empty<CustomerDailyParameterViewModel>();
        public IReadOnlyList<CustomerProductGroupViewModel> ProductGroups { get; init; } = Array.Empty<CustomerProductGroupViewModel>();
        public DateOnly? StartDate { get; init; }
        public DateOnly? EndDate { get; init; }
        public bool IncludeKasmir { get; init; } = true;
        public bool IncludeNagrada { get; init; } = true;
        public bool IncludeUnit { get; init; } = true;
        public bool IncludeM2 { get; init; } = true;
        public bool ShowM2Total { get; init; }
        public bool ShowQuantity { get; init; }
        public bool ShowTotalPrice { get; init; } = true;
        public bool ShowPossibleEarnings { get; init; }
        public string? ValidationMessage { get; init; }
    }

    public sealed class CustomerDailyParameterViewModel
    {
        public DateTime SaleDate { get; init; }
        public decimal M2Total { get; init; }
        public int Quantity { get; init; }
        public decimal TotalPrice { get; init; }
        public decimal PossibleEarnings { get; init; }
    }

    public sealed class CustomerProductGroupViewModel
    {
        public string ProductNumber { get; init; } = string.Empty;
        public string ProductName { get; init; } = string.Empty;
        public int TotalQuantityPerM2 { get; init; }
        public int TotalQuantityPerUnit { get; init; }
        public decimal TotalM2 { get; init; }
        public bool HasM2Products { get; init; }
        public bool HasUnitProducts { get; init; }
    }
}
