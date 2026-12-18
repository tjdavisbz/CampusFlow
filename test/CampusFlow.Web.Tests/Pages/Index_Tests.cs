using System;
using System.Net;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Xunit;

namespace CampusFlow.Pages;

[Collection(CampusFlowTestConsts.CollectionDefinitionName)]
public class Index_Tests : CampusFlowWebTestBase
{
    [Fact]
    public async Task Anonymous_entrance_offers_shared_portal_login_and_account_help()
    {
        Client.BaseAddress = new Uri("https://localhost");
        var root = await Client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Found, root.StatusCode);
        Assert.Equal("/Account/Portal", root.Headers.Location?.OriginalString);
        var response = await Client.GetAsync("/Account/Portal?returnUrl=%2FSchedule");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        var doc = new HtmlDocument(); doc.LoadHtml(html);
        Assert.Equal("Nelson Portal", doc.DocumentNode.SelectSingleNode("//h1").InnerText);
        Assert.DoesNotContain("Student Portal", html);
        Assert.Contains("Welcome, students, faculty and staff.", html);
        Assert.NotNull(doc.DocumentNode.SelectSingleNode("//a[@href='/Account/MicrosoftLogin?returnUrl=%2FSchedule']"));
        Assert.Equal(2, doc.DocumentNode.SelectNodes("//a[@href='/Account/PasswordReset?handler=Start']").Count);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Landing_never_passes_an_external_return_destination_to_login()
    {
        Client.BaseAddress = new Uri("https://localhost");
        var response = await Client.GetAsync("/Account/Portal?returnUrl=https%3A%2F%2Fexample.com%2F");
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var doc = new HtmlDocument(); doc.LoadHtml(await response.Content.ReadAsStringAsync());
        Assert.NotNull(doc.DocumentNode.SelectSingleNode("//a[@href='/Account/MicrosoftLogin']"));
        Assert.DoesNotContain("example.com",doc.DocumentNode.InnerHtml);
    }
}
