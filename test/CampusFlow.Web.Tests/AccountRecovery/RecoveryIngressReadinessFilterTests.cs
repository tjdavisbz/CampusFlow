using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using CampusFlow.Web.AccountRecovery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CampusFlow.AccountRecoveryTests;

public sealed class RecoveryIngressReadinessFilterTests
{
    [Fact]
    public async Task Observation_precedes_forwarding_and_logs_the_internal_peer_once()
    {
        var records = new Records(); using var logs = LoggerFactory.Create(b => b.AddProvider(records));
        var services = new ServiceCollection(); services.AddSingleton(logs);
        services.AddSingleton<IStartupFilter>(new LaterFilter());
        RecoveryIngressReadinessFilter.Register(services);
        using var provider = services.BuildServiceProvider();
        var filters = provider.GetServices<IStartupFilter>();
        Assert.IsType<RecoveryIngressReadinessFilter>(System.Linq.Enumerable.First(filters));
        var app = new ApplicationBuilder(provider);
        Action<IApplicationBuilder> configure = b => b.Run(c => Task.CompletedTask);
        foreach (var filter in System.Linq.Enumerable.Reverse(filters)) configure = filter.Configure(configure);
        configure(app); var pipeline = app.Build();
        for (var i = 0; i < 2; i++)
        {
            var context = new DefaultHttpContext(); context.Request.Method = "GET";
            context.Request.Path = "/Account/PasswordReset"; context.Connection.RemoteIpAddress = IPAddress.Parse("169.254.129.1");
            context.Request.Headers["X-Forwarded-For"] = "169.254.200.1";
            await pipeline(context);
            Assert.Equal(IPAddress.Parse("203.0.113.2"), context.Connection.RemoteIpAddress);
        }
        Assert.Single(records.Messages);
        Assert.Contains("169.254.129.1", records.Messages[0]);
        Assert.DoesNotContain("203.0.113.2", records.Messages[0]);
        Assert.DoesNotContain("169.254.200.1", records.Messages[0]);
    }
    private sealed class LaterFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        { app.Use(async (c, continuation) => { c.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.2"); await continuation(); }); next(app); };
    }
    private sealed class Records : ILoggerProvider, ILogger
    {
        public readonly List<string> Messages = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, error));
    }
}
