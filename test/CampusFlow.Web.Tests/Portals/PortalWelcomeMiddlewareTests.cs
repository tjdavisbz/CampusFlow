using System.Security.Claims;
using System.Threading.Tasks;
using CampusFlow.Web.Portals;
using Microsoft.AspNetCore.Http;
using Xunit;
namespace CampusFlow.Portals;
public sealed class PortalWelcomeMiddlewareTests
{
    [Theory] [InlineData("GET","/",false,true)] [InlineData("HEAD","/",false,true)]
    [InlineData("GET","/",true,false)] [InlineData("POST","/",false,false)]
    [InlineData("GET","/BillApproval",false,false)] [InlineData("GET","/Account/Login",false,false)]
    [InlineData("GET","/signin-oidc",false,false)]
    public async Task Only_anonymous_home_requests_receive_the_shared_welcome_page(string method,string path,bool authenticated,bool redirect)
    {
        var continued=false;var middleware=new PortalWelcomeMiddleware(_=>{continued=true;return Task.CompletedTask;});
        var context=new DefaultHttpContext();context.Request.Method=method;context.Request.Path=path;
        if(authenticated)context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.Name,"staff")},"test"));
        await middleware.InvokeAsync(context);
        Assert.Equal(!redirect,continued);if(redirect){Assert.Equal(302,context.Response.StatusCode);Assert.Equal("/Account/Portal",context.Response.Headers.Location.ToString());}
    }
}
