using System.Drawing;
using System.Security.Cryptography;
using Inventar.Data;
using Inventar.Models;
using Inventar.Services;
using Inventar.ViewModels.Inventory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using ZXing;
using ZXing.QrCode;

namespace Inventar.Controllers;

[AllowAnonymous]
public sealed class LiveCartDisplayController : Controller
{
    private const string DeviceCookieName = "InventarLiveCartDisplay";
    private static readonly TimeSpan DeviceHeartbeatInterval = TimeSpan.FromSeconds(10);
    private readonly ApplicationDbContext _context;
    private readonly ILiveCartDisplayService _liveCartDisplayService;

    public LiveCartDisplayController(
        ApplicationDbContext context,
        ILiveCartDisplayService liveCartDisplayService)
    {
        _context = context;
        _liveCartDisplayService = liveCartDisplayService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var device = await GetOrCreateDeviceAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(device.PairingToken))
        {
            // Devices paired before persistent QR linking had their setup token removed.
            // Give those existing TVs a new token the first time they open this version.
            device.PairingToken = GenerateToken();
            await _context.SaveChangesAsync(cancellationToken);
        }

        var isPaired = !string.IsNullOrWhiteSpace(device.DisplayName) && device.PairedUtc.HasValue;

        return View(new LiveCartDisplayWaitingViewModel
        {
            IsPaired = isPaired,
            DisplayName = device.DisplayName,
            // Keep the QR on the TV permanently: before setup it opens naming, afterwards it
            // reconnects the authenticated phone directly to this already-named display.
            PairingQrUrl = Url.Action(nameof(PairingQr), new { token = device.PairingToken })
        });
    }

    // The TV has no account. Its random, HttpOnly cookie identifies its physical screen.
    [HttpGet]
    public async Task<IActionResult> DeviceState(CancellationToken cancellationToken)
    {
        var device = await GetCurrentDeviceAsync(markSeen: true, cancellationToken);
        if (device is null)
        {
            return Ok(new { active = false, paired = false });
        }

        var isPaired = !string.IsNullOrWhiteSpace(device.DisplayName) && device.PairedUtc.HasValue;
        return _liveCartDisplayService.TryGetDisplayCode(device.Id, out var code)
            ? Ok(new { active = true, code, paired = isPaired })
            : Ok(new { active = false, paired = isPaired });
    }

    [HttpGet]
    public async Task<IActionResult> PairingQr(string? token, CancellationToken cancellationToken)
    {
        var device = await FindPairingDeviceAsync(token, cancellationToken);
        if (device is null)
        {
            return NotFound();
        }

        var isPaired = !string.IsNullOrWhiteSpace(device.DisplayName) && device.PairedUtc.HasValue;
        var pairingUrl = Url.Action(
                isPaired ? nameof(Connect) : nameof(Pair),
                "LiveCartDisplay",
                new { token = device.PairingToken },
                Request.Scheme)
            ?? throw new InvalidOperationException("Unable to create the TV pairing URL.");
        return File(CreateQrPng(pairingUrl), "image/png");
    }

    [HttpGet]
    [Authorize(Roles = "admin,superadmin,employee")]
    public async Task<IActionResult> Connect(string? token, CancellationToken cancellationToken)
    {
        var device = await FindPairingDeviceAsync(token, cancellationToken);
        if (device is null)
        {
            return View("Unavailable");
        }

        if (string.IsNullOrWhiteSpace(device.DisplayName) || !device.PairedUtc.HasValue)
        {
            return RedirectToAction(nameof(Pair), new { token = device.PairingToken });
        }

        // The QR belongs to a physical TV. Returning to the scanner lets the phone keep its
        // current cart while attaching that cart to the chosen display.
        return RedirectToAction(
            "QRCodeScanning",
            "InventoryItem",
            new { liveCartDisplayId = device.Id });
    }

    [HttpGet]
    [Authorize(Roles = "admin,superadmin,employee")]
    public async Task<IActionResult> Pair(string? token, CancellationToken cancellationToken)
    {
        var device = await FindPairingDeviceAsync(token, cancellationToken);
        if (device is null)
        {
            return View("Unavailable");
        }

        return View(new LiveCartDisplayPairViewModel { PairingToken = device.PairingToken! });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "admin,superadmin,employee")]
    public async Task<IActionResult> Pair(LiveCartDisplayPairViewModel model, CancellationToken cancellationToken)
    {
        var device = await FindPairingDeviceAsync(model.PairingToken, cancellationToken);
        if (device is null)
        {
            return View("Unavailable");
        }

        var displayName = model.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(displayName))
        {
            ModelState.AddModelError(nameof(model.DisplayName), "Unesite naziv TV prikaza.");
        }
        else if (displayName.Length > 80)
        {
            ModelState.AddModelError(nameof(model.DisplayName), "Naziv TV prikaza može imati najviše 80 znakova.");
        }
        else if (await _context.LiveCartDisplayDevices.AnyAsync(
                     candidate => candidate.Id != device.Id && candidate.DisplayName == displayName,
                     cancellationToken))
        {
            ModelState.AddModelError(nameof(model.DisplayName), "TV prikaz sa ovim nazivom već postoji.");
        }

        if (!ModelState.IsValid)
        {
            model.DisplayName = displayName ?? string.Empty;
            return View(model);
        }

        device.DisplayName = displayName;
        device.PairedUtc = DateTime.UtcNow;
        await _context.SaveChangesAsync(cancellationToken);

        return View("PairComplete", new LiveCartDisplayPairViewModel { DisplayName = displayName! });
    }

    [HttpGet]
    public IActionResult Display(string? code)
    {
        if (!_liveCartDisplayService.TryGetSnapshot(code, out _))
        {
            return View("Unavailable");
        }

        return View(model: code!.Trim());
    }

    [HttpGet]
    public IActionResult Snapshot(string? code)
    {
        Response.Headers[HeaderNames.CacheControl] = "no-store, no-cache, max-age=0";
        if (!_liveCartDisplayService.TryGetSnapshot(code, out var snapshot))
        {
            return Ok(new { active = false });
        }

        return Ok(new
        {
            active = true,
            updatedAtUtc = snapshot.UpdatedAtUtc,
            totalQuantity = snapshot.TotalQuantity,
            totalPrice = snapshot.TotalPrice,
            changedLineId = snapshot.ChangedLineId,
            items = snapshot.Items.Select(item => new
            {
                item.LineId,
                item.ProductName,
                item.Size,
                item.Quantity
            })
        });
    }

    private async Task<LiveCartDisplayDevice> GetOrCreateDeviceAsync(CancellationToken cancellationToken)
    {
        var existingDevice = await GetCurrentDeviceAsync(markSeen: true, cancellationToken);
        if (existingDevice is not null)
        {
            return existingDevice;
        }

        var now = DateTime.UtcNow;
        var device = new LiveCartDisplayDevice
        {
            DeviceToken = GenerateToken(),
            PairingToken = GenerateToken(),
            CreatedUtc = now,
            LastSeenUtc = now
        };
        _context.LiveCartDisplayDevices.Add(device);
        await _context.SaveChangesAsync(cancellationToken);
        SetDeviceCookie(device);
        return device;
    }

    private async Task<LiveCartDisplayDevice?> GetCurrentDeviceAsync(bool markSeen, CancellationToken cancellationToken)
    {
        if (!TryGetDeviceCookie(out var deviceId, out var deviceToken))
        {
            return null;
        }

        var device = await _context.LiveCartDisplayDevices
            .SingleOrDefaultAsync(candidate => candidate.Id == deviceId && candidate.DeviceToken == deviceToken, cancellationToken);
        if (device is null)
        {
            Response.Cookies.Delete(DeviceCookieName);
            return null;
        }

        if (markSeen && DateTime.UtcNow - device.LastSeenUtc >= DeviceHeartbeatInterval)
        {
            device.LastSeenUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancellationToken);
        }

        return device;
    }

    private async Task<LiveCartDisplayDevice?> FindPairingDeviceAsync(string? pairingToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(pairingToken))
        {
            return null;
        }

        return await _context.LiveCartDisplayDevices.SingleOrDefaultAsync(
            device => device.PairingToken == pairingToken.Trim(),
            cancellationToken);
    }

    private bool TryGetDeviceCookie(out int deviceId, out string deviceToken)
    {
        deviceId = 0;
        deviceToken = string.Empty;
        var rawCookie = Request.Cookies[DeviceCookieName];
        if (string.IsNullOrWhiteSpace(rawCookie))
        {
            return false;
        }

        var segments = rawCookie.Split(':', 2, StringSplitOptions.TrimEntries);
        return segments.Length == 2 && int.TryParse(segments[0], out deviceId) && !string.IsNullOrWhiteSpace(segments[1]) &&
               (deviceToken = segments[1]).Length > 0;
    }

    private void SetDeviceCookie(LiveCartDisplayDevice device)
    {
        Response.Cookies.Append(DeviceCookieName, $"{device.Id}:{device.DeviceToken}", new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax,
            Secure = Request.IsHttps,
            Expires = DateTimeOffset.UtcNow.AddYears(1)
        });
    }

    private static string GenerateToken()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    }

    private static byte[] CreateQrPng(string payload)
    {
        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions
            {
                Height = 420,
                Width = 420,
                Margin = 1,
                CharacterSet = "UTF-8"
            }
        };
        var pixelData = writer.Write(payload);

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
        return stream.ToArray();
    }
}
