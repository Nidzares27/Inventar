using Microsoft.AspNetCore.Http;
using Newtonsoft.Json;

namespace Inventar.Utils;

public sealed class SaleEditSessionContext
{
    public List<int> ExistingSaleIds { get; set; } = new();
    public string CustomerFullName { get; set; } = string.Empty;
    public DateTime SaleTime { get; set; }
    public DateTime? SaleDate { get; set; }
    public bool IsGroupedByDay { get; set; }
    public string? PlannedPaymentType { get; set; }
    public string? ReturnToDetailsUrl { get; set; }
    public bool IsReservation { get; set; }
    public int? DailySalesCompletionId { get; set; }
}

public static class SaleEditSession
{
    private const string SessionKey = "saleEditContext";

    public static SaleEditSessionContext? Get(ISession session)
    {
        var serializedContext = session.GetString(SessionKey);
        if (string.IsNullOrWhiteSpace(serializedContext))
        {
            return null;
        }

        try
        {
            return JsonConvert.DeserializeObject<SaleEditSessionContext>(serializedContext);
        }
        catch (JsonException)
        {
            session.Remove(SessionKey);
            return null;
        }
    }

    public static void Set(ISession session, SaleEditSessionContext context)
    {
        session.SetString(SessionKey, JsonConvert.SerializeObject(context));
    }

    public static void Clear(ISession session)
    {
        session.Remove(SessionKey);
    }
}
