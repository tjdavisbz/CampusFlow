using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace CampusFlow.Web.Portals;

/// <summary>Offer account help at the shared portal entrance; keep protected pages protected.</summary>
public sealed class PortalWelcomeMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
            context.Request.Path == "/" && context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Redirect("/Account/Portal");
            return Task.CompletedTask;
        }
        return next(context);
    }
}
