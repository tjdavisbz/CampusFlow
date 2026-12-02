using System;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusFlow.Web.AccountRecovery;

// Run before the framework's automatic forwarding filter, so readiness observes
// the socket peer rather than a rewritten client address. No headers are trusted
// or changed by this diagnostic, and public client addresses are never recorded.
internal sealed class RecoveryIngressReadinessFilter(ILoggerFactory logs) : IStartupFilter
{
    private int observed;
    internal static void Register(IServiceCollection services) =>
        services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter, RecoveryIngressReadinessFilter>());

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (http, continuation) =>
        {
            if (HttpMethods.IsGet(http.Request.Method) &&
                http.Request.Path.Equals("/Account/PasswordReset", StringComparison.OrdinalIgnoreCase) &&
                RecoveryClientAddress.LinkLocalPeer(http) is string peer &&
                Interlocked.Exchange(ref observed, 1) == 0)
                logs.CreateLogger("CampusFlow.AccountRecovery.ProxyReadiness")
                    .LogInformation("Recovery ingress proxy observed: {ProxyAddress}", peer);
            await continuation();
        });
        next(app);
    };
}
