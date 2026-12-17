namespace Inventar.Models;

public sealed class LiveCartDisplayDevice
{
    public int Id { get; set; }

    // Stored in the TV browser cookie so the display can identify itself without a login.
    public string DeviceToken { get; set; } = string.Empty;

    // The persistent QR token identifies this physical TV to an authenticated phone.
    // Before setup it opens the naming form; afterwards it reconnects the phone to the TV.
    public string? PairingToken { get; set; }

    public string? DisplayName { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime LastSeenUtc { get; set; }

    public DateTime? PairedUtc { get; set; }
}
