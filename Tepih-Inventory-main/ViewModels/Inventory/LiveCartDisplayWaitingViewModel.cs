namespace Inventar.ViewModels.Inventory;

public sealed class LiveCartDisplayWaitingViewModel
{
    public bool IsPaired { get; init; }
    public string? DisplayName { get; init; }
    public string? PairingQrUrl { get; init; }
}

public sealed class LiveCartDisplayPairViewModel
{
    public string PairingToken { get; init; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}
