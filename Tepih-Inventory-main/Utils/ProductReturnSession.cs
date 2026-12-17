using Inventar.ViewModels.Inventory;
using Microsoft.AspNetCore.Http;
using Newtonsoft.Json;

namespace Inventar.Utils;

public sealed class ProductReturnSessionContext
{
    public string CustomerFullName { get; set; } = string.Empty;
    public List<ScannedProductViewModel> Products { get; set; } = new();
}

public static class ProductReturnSession
{
    private const string SessionKey = "productReturnContext";

    public static ProductReturnSessionContext? Get(ISession session)
    {
        var serializedContext = session.GetString(SessionKey);
        if (string.IsNullOrWhiteSpace(serializedContext))
        {
            return null;
        }

        try
        {
            return JsonConvert.DeserializeObject<ProductReturnSessionContext>(serializedContext);
        }
        catch (JsonException)
        {
            session.Remove(SessionKey);
            return null;
        }
    }

    public static void Set(ISession session, ProductReturnSessionContext context) =>
        session.SetString(SessionKey, JsonConvert.SerializeObject(context));

    public static void Clear(ISession session) => session.Remove(SessionKey);
}
