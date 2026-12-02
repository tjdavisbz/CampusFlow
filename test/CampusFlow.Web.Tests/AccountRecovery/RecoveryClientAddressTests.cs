using System.Collections.Generic;
using System.Net;
using CampusFlow.Web.AccountRecovery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampusFlow.AccountRecoveryTests;

public sealed class RecoveryClientAddressTests
{
    [Theory]
    [InlineData("169.254.129.1", "169.254.129.1")]
    [InlineData("::ffff:169.254.129.1", "169.254.129.1")]
    [InlineData("203.0.113.25", null)]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::1", "::1")]
    [InlineData("10.4.2.1", "10.4.2.1")]
    [InlineData("172.16.0.1", "172.16.0.1")]
    [InlineData("192.168.0.1", "192.168.0.1")]
    [InlineData("172.32.0.1", null)]
    public void Readiness_observation_only_returns_the_actual_private_peer(string peer, string? expected)
    {
        var context = new DefaultHttpContext(); context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Headers["X-Forwarded-For"] = "169.254.130.1";
        Assert.Equal(expected, RecoveryClientAddress.LinkLocalPeer(context));
    }
    [Fact]
    public async System.Threading.Tasks.Task Native_socket_peer_is_used_instead_of_a_rewritten_http_address()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new System.Net.Sockets.TcpClient();
        var pending = listener.AcceptSocketAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var socket = await pending;
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.25");
        context.Features.Set<Microsoft.AspNetCore.Connections.Features.IConnectionSocketFeature>(new NativeSocket(socket));
        Assert.Equal("127.0.0.1", RecoveryClientAddress.LinkLocalPeer(context));
    }
    private sealed class NativeSocket(System.Net.Sockets.Socket socket) : Microsoft.AspNetCore.Connections.Features.IConnectionSocketFeature
    { public System.Net.Sockets.Socket Socket { get; } = socket; }
    [Theory]
    [InlineData("MicrosoftWriteback", true)]
    [InlineData("MicrosoftPasswordProfile", true)]
    [InlineData("Disabled", false)]
    [InlineData(null, false)]
    public void Both_live_recovery_backends_require_the_verified_proxy(string? backend, bool required)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["PasswordRecovery:Backend"] = backend }).Build();
        Assert.Equal(required, RecoveryClientAddress.RequiresTrustedProxy(config));
    }
    private static IConfiguration Config(string proxy="10.0.0.5")=>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        { ["PasswordRecovery:Backend"]="MicrosoftWriteback",["PasswordRecovery:TrustedProxyIps:0"]=proxy }).Build();
    [Theory]
    [InlineData("203.0.113.25","203.0.113.25")]
    [InlineData("198.51.100.1, 203.0.113.25","203.0.113.25")]
    [InlineData("198.51.100.1, 203.0.113.25:54321","203.0.113.25")]
    [InlineData("2001:db8::1","2001:db8::1")]
    public void Only_the_immediate_trusted_proxy_can_supply_the_client_identity(string header,string expected)
    {var context=new DefaultHttpContext();context.Connection.RemoteIpAddress=IPAddress.Parse("10.0.0.5");context.Request.Headers["X-Forwarded-For"]=header;Assert.Equal(expected,RecoveryClientAddress.Resolve(context,Config()));}
    [Theory][InlineData("")][InlineData("not-an-address")][InlineData("203.0.113.25,")][InlineData("0.0.0.0")][InlineData("::")]
    public void Missing_or_invalid_forwarded_identity_is_unavailable(string header)
    {var context=new DefaultHttpContext();context.Connection.RemoteIpAddress=IPAddress.Parse("10.0.0.5");context.Request.Headers["X-Forwarded-For"]=header;Assert.Null(RecoveryClientAddress.Resolve(context,Config()));}
    [Fact]public void Untrusted_peer_cannot_spoof_a_rate_limit_identity()
    {var context=new DefaultHttpContext();context.Connection.RemoteIpAddress=IPAddress.Parse("198.51.100.2");context.Request.Headers["X-Forwarded-For"]="203.0.113.25";Assert.Null(RecoveryClientAddress.Resolve(context,Config()));}
    [Theory][InlineData("0.0.0.0")][InlineData("::")][InlineData("10.0.0.0/8")][InlineData("*")][InlineData("")]
    public void Wildcard_or_unknown_proxy_configuration_is_rejected(string proxy)=>Assert.False(RecoveryClientAddress.HasConfiguration(Config(proxy)));
    [Fact]public void Automatic_unrestricted_forwarding_cannot_replace_the_verified_peer()
    {var config=(IConfigurationRoot)Config();config["ASPNETCORE_FORWARDEDHEADERS_ENABLED"]="true";Assert.False(RecoveryClientAddress.HasConfiguration(config));}
}
