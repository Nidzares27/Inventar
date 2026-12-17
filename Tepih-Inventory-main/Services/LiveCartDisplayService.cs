using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Inventar.Services;

public interface ILiveCartDisplayService
{
    LiveCartDisplaySession CreateOrRefresh(string? currentCode, int displayDeviceId);
    bool TryPublish(string? code, LiveCartDisplaySnapshot snapshot);
    bool TryGetSnapshot(string? code, out LiveCartDisplaySnapshot snapshot);
    bool IsDisplayActive(int displayDeviceId, string? exceptCode = null);
    bool TryGetDisplayCode(int displayDeviceId, out string code);
    bool EndSession(string? code);
    bool EndDisplaySession(int displayDeviceId);
}

public sealed class LiveCartDisplayService : ILiveCartDisplayService
{
    private const int CodeLength = 32;
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(20);
    private const string CodeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, LiveCartDisplaySession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<int, string> _displayCodes = new();

    public LiveCartDisplaySession CreateOrRefresh(string? currentCode, int displayDeviceId)
    {
        lock (_sync)
        {
            if (TryGetSessionUnsafe(currentCode, out var existingSession) &&
                existingSession.DisplayDeviceId == displayDeviceId)
            {
                var refreshedSession = existingSession with { ExpiresAtUtc = DateTimeOffset.UtcNow.Add(SessionLifetime) };
                _sessions[existingSession.Code] = refreshedSession;
                _displayCodes[displayDeviceId] = existingSession.Code;
                return refreshedSession;
            }

            if (existingSession is not null)
            {
                RemoveSessionUnsafe(existingSession);
            }

            if (TryGetDisplayCodeUnsafe(displayDeviceId, out var existingDisplayCode) &&
                TryGetSessionUnsafe(existingDisplayCode, out var existingDisplaySession))
            {
                RemoveSessionUnsafe(existingDisplaySession);
            }

            for (var attempt = 0; attempt < 10; attempt++)
            {
                var code = GenerateCode();
                var session = new LiveCartDisplaySession(
                    code,
                    displayDeviceId,
                    DateTimeOffset.UtcNow.Add(SessionLifetime),
                    LiveCartDisplaySnapshot.Empty);

                if (_sessions.TryAdd(code, session))
                {
                    _displayCodes[displayDeviceId] = code;
                    return session;
                }
            }

            throw new InvalidOperationException("Unable to create a live cart display session.");
        }
    }

    public bool TryPublish(string? code, LiveCartDisplaySnapshot snapshot)
    {
        lock (_sync)
        {
            if (!TryGetSessionUnsafe(code, out var session))
            {
                return false;
            }

            var updatedSession = session with
            {
                ExpiresAtUtc = DateTimeOffset.UtcNow.Add(SessionLifetime),
                Snapshot = snapshot with
                {
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                    ChangedLineId = GetChangedLineId(session.Snapshot, snapshot)
                }
            };
            _sessions[session.Code] = updatedSession;
            return true;
        }
    }

    private static string? GetChangedLineId(
        LiveCartDisplaySnapshot previousSnapshot,
        LiveCartDisplaySnapshot currentSnapshot)
    {
        var previousLines = previousSnapshot.Items.ToDictionary(line => line.LineId, StringComparer.Ordinal);

        // A cart refresh happens every second, so identify a real visible row change instead of
        // assuming the first line is the one that was last scanned or edited.
        return currentSnapshot.Items
            .Where(line =>
                !previousLines.TryGetValue(line.LineId, out var previousLine) ||
                previousLine.Quantity != line.Quantity ||
                !string.Equals(previousLine.ProductName, line.ProductName, StringComparison.Ordinal) ||
                !string.Equals(previousLine.Size, line.Size, StringComparison.Ordinal))
            .OrderByDescending(line => line.ActivityOrder)
            .Select(line => line.LineId)
            .FirstOrDefault();
    }

    public bool TryGetSnapshot(string? code, out LiveCartDisplaySnapshot snapshot)
    {
        lock (_sync)
        {
            if (TryGetSessionUnsafe(code, out var session))
            {
                snapshot = session.Snapshot;
                return true;
            }

            snapshot = LiveCartDisplaySnapshot.Empty;
            return false;
        }
    }

    public bool IsDisplayActive(int displayDeviceId, string? exceptCode = null)
    {
        lock (_sync)
        {
            if (!TryGetDisplayCodeUnsafe(displayDeviceId, out var code) ||
                !TryGetSessionUnsafe(code, out _))
            {
                return false;
            }

            return !string.Equals(code, exceptCode?.Trim(), StringComparison.Ordinal);
        }
    }

    public bool TryGetDisplayCode(int displayDeviceId, out string code)
    {
        lock (_sync)
        {
            return TryGetDisplayCodeUnsafe(displayDeviceId, out code);
        }
    }

    public bool EndSession(string? code)
    {
        lock (_sync)
        {
            if (!TryGetSessionUnsafe(code, out var session))
            {
                return false;
            }

            RemoveSessionUnsafe(session);
            return true;
        }
    }

    public bool EndDisplaySession(int displayDeviceId)
    {
        lock (_sync)
        {
            if (!TryGetDisplayCodeUnsafe(displayDeviceId, out var code) ||
                !TryGetSessionUnsafe(code, out var session))
            {
                return false;
            }

            RemoveSessionUnsafe(session);
            return true;
        }
    }

    private bool TryGetDisplayCodeUnsafe(int displayDeviceId, out string code)
    {
        code = string.Empty;
        if (!_displayCodes.TryGetValue(displayDeviceId, out var storedCode))
        {
            return false;
        }

        if (TryGetSessionUnsafe(storedCode, out _))
        {
            code = storedCode;
            return true;
        }

        _displayCodes.TryRemove(displayDeviceId, out _);
        return false;
    }

    private bool TryGetSessionUnsafe(string? code, out LiveCartDisplaySession session)
    {
        session = default!;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var normalizedCode = code.Trim().ToUpperInvariant();
        if (!_sessions.TryGetValue(normalizedCode, out var storedSession))
        {
            return false;
        }

        if (storedSession.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            session = storedSession;
            return true;
        }

        RemoveSessionUnsafe(storedSession);
        return false;
    }

    private void RemoveSessionUnsafe(LiveCartDisplaySession session)
    {
        _sessions.TryRemove(session.Code, out _);
        if (_displayCodes.TryGetValue(session.DisplayDeviceId, out var mappedCode) &&
            string.Equals(mappedCode, session.Code, StringComparison.Ordinal))
        {
            _displayCodes.TryRemove(session.DisplayDeviceId, out _);
        }
    }

    private static string GenerateCode()
    {
        Span<char> code = stackalloc char[CodeLength];
        for (var index = 0; index < code.Length; index++)
        {
            code[index] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        }

        return new string(code);
    }
}

public sealed record LiveCartDisplaySession(
    string Code,
    int DisplayDeviceId,
    DateTimeOffset ExpiresAtUtc,
    LiveCartDisplaySnapshot Snapshot);

public sealed record LiveCartDisplaySnapshot(
    IReadOnlyList<LiveCartDisplayLine> Items,
    int TotalQuantity,
    decimal TotalPrice,
    DateTimeOffset UpdatedAtUtc,
    string? ChangedLineId = null)
{
    public static LiveCartDisplaySnapshot Empty { get; } = new([], 0, 0m, DateTimeOffset.UtcNow);
}

public sealed record LiveCartDisplayLine(
    string LineId,
    long ActivityOrder,
    string ProductNumber,
    string ProductName,
    string Size,
    int Quantity,
    decimal Price,
    decimal Rabat,
    decimal DiscountedPrice,
    decimal TotalPrice);
