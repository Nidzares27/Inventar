using Microsoft.AspNetCore.Mvc;

namespace Inventar.Services;

public interface IRazorPartialRenderer
{
    Task<string> RenderAsync(ControllerContext controllerContext, string viewPath, object model);
}
