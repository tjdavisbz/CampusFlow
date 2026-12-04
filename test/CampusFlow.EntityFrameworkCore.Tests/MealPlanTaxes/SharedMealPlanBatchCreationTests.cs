using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampusFlow.MealPlanTaxes;

public class SharedMealPlanBatchCreationTests
{
    private sealed class Fixture : HttpMessageHandler
    {
        public readonly ConcurrentDictionary<int, SharedBillingBatchIdentity> Rows = new();
        public readonly HashSet<int> NotListed = new();
        public readonly List<JsonObject> Posts = new();
        private readonly SemaphoreSlim _gate = new(1);
        public bool LostReply, RejectPost;
        public int DelayReads, Calls;
        public Dictionary<string, string?> Settings = new()
        {
            ["MealPlans:SharedBatchMasterId"] = "300", ["MealPlanTax:Enabled"] = "true",
            ["MealPlanTax:EnableNonProductionWrites"] = "true", ["MealPlanTax:EnableProductionWrites"] = "false",
            ["App:EnvironmentLabel"] = "NON-PRODUCTION",
            ["StudentInformationSystems:Providers:ThesisElements:Api:BaseUrl"] = "https://app-elm-nonprod-usc-integrationapi.azurewebsites.net",
            ["StudentInformationSystems:Providers:ThesisElements:Api:RegistrationBaseUrl"] = "https://np-usc-gateway.thesiscloud.com",
            ["StudentInformationSystems:Providers:ThesisElements:Api:TenantHost"] = "el-np-nel.thesiscloud.com",
            ["StudentInformationSystems:Providers:ThesisElements:Api:Username"] = "test",
            ["StudentInformationSystems:Providers:ThesisElements:Api:Password"] = "test",
            ["ConnectionStrings:ThesisElementsReadOnly"] = "Server=sql-elm-nonprod-usc-replica.database.windows.net;Database=EL-NP-NEL-DB;"
        };
        public ElementsSharedMealPlanBatchProvider Service() => new(new ConfigurationBuilder().AddInMemoryCollection(Settings).Build(),
            new HttpClient(this), async ct => { await _gate.WaitAsync(ct); return new Lease(_gate); },
            (id, _) => Task.FromResult(id == 301 && DelayReads-- > 0 ? null : Rows.GetValueOrDefault(id)), _ => Task.CompletedTask);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; JsonNode data;
            if (request.RequestUri!.AbsolutePath.EndsWith("Authenticate")) data = new JsonObject { ["token"] = "test" };
            else
            {
                Assert.Equal("np-usc-gateway.thesiscloud.com", request.RequestUri.Host);
                if (request.Method == HttpMethod.Post)
                {
                    Assert.EndsWith("/batches/batch-master", request.RequestUri.AbsolutePath);
                    Posts.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject());
                    if (RejectPost) return new(HttpStatusCode.BadRequest) { Content = new StringContent("{\"isSuccess\":false,\"data\":false}") };
                    Rows[301] = Batch(301);
                    if (LostReply) throw new HttpRequestException("Reply lost after commit");
                    data = JsonValue.Create(true)!;
                }
                else
                {
                    Assert.EndsWith("/cashier-entry/select-items", request.RequestUri.AbsolutePath);
                    var list = new JsonArray();
                    foreach (var row in Rows.Values.Where(x => !NotListed.Contains(x.Id)))
                        list.Add(new JsonObject { ["batchMasterID"] = row.Id, ["comment"] = row.Comment });
                    data = new JsonObject { ["batchMasterList"] = list };
                }
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["isSuccess"] = true, ["data"] = data }.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
    private sealed class Lease(SemaphoreSlim gate) : IAsyncDisposable
    { public ValueTask DisposeAsync() { gate.Release(); return ValueTask.CompletedTask; } }
    private static SharedBillingBatchIdentity Batch(int id, string status = "Open", int module = 2, bool termBased = true) =>
        new(id, "Meal Plan Charges", status, module, termBased);

    [Fact] public async Task Missing_shared_batch_is_created_once_and_reused_across_new_service_instances()
    {
        var f = new Fixture();
        Assert.Equal(301, await f.Service().EnsureAsync()); Assert.Equal(301, await f.Service().EnsureAsync());
        var body = Assert.Single(f.Posts);
        Assert.Equal("Meal Plan Charges", body["comment"]!.GetValue<string>());
        Assert.Equal(2, body["mod"]!.GetValue<int>()); Assert.True(body["termBased"]!.GetValue<bool>());
        Assert.Equal(0, body["campus"]!.GetValue<int>()); Assert.Equal(4, body.Count);
    }
    [Fact] public async Task Concurrent_first_use_requests_create_one_shared_batch()
    {
        var f = new Fixture();
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => f.Service().EnsureAsync())));
        Assert.All(ids, id => Assert.Equal(301, id)); Assert.Single(f.Posts);
    }
    [Fact] public async Task Read_only_lookup_does_not_create_a_missing_destination()
    {
        var f = new Fixture(); Assert.Null(await f.Service().FindExistingAsync()); Assert.Empty(f.Posts);
    }
    [Fact] public async Task Read_only_lookup_uses_the_integration_accounts_visible_batch_without_touching_a_staff_batch()
    {
        var f = new Fixture(); f.Rows[301] = Batch(301); f.Rows[302] = Batch(302); f.NotListed.Add(302);
        Assert.Equal(301, await f.Service().FindExistingAsync()); Assert.Empty(f.Posts); Assert.Equal(2, f.Rows.Count);
    }
    [Theory] [InlineData(300)] [InlineData(302)]
    public async Task An_existing_open_preferred_or_replacement_batch_is_reused(int id)
    {
        var f = new Fixture(); f.Rows[id] = Batch(id);
        Assert.Equal(id, await f.Service().EnsureAsync()); Assert.Empty(f.Posts);
    }
    [Fact] public async Task A_closed_or_distributed_batch_gets_one_new_header()
    {
        var f = new Fixture(); f.Rows[300] = Batch(300, "Closed");
        Assert.Equal(301, await f.Service().EnsureAsync()); Assert.Equal("Closed", f.Rows[300].Status);
        Assert.Single(f.Posts);
        f.Rows.TryRemove(301, out _);
        Assert.Equal(301, await f.Service().EnsureAsync()); Assert.Equal(2, f.Posts.Count);
    }
    [Fact] public async Task A_deleted_header_still_in_the_replica_is_not_reused()
    {
        var f = new Fixture(); f.Rows[300] = Batch(300); f.NotListed.Add(300);
        Assert.Equal(301, await f.Service().EnsureAsync()); Assert.Single(f.Posts);
    }
    [Fact] public async Task A_generated_student_life_batch_does_not_replace_the_shared_cashier_batch()
    {
        var f = new Fixture(); f.Rows[90] = Batch(90, module: 15);
        Assert.Equal(301, await f.Service().EnsureAsync()); Assert.Single(f.Posts); Assert.Equal(15, f.Rows[90].SourceModule);
    }
    [Fact] public async Task A_lost_success_reply_is_read_back_without_resending_creation()
    {
        var f = new Fixture { LostReply = true, DelayReads = 3 };
        Assert.Equal(301, await f.Service().EnsureAsync()); Assert.Equal(301, await f.Service().EnsureAsync()); Assert.Single(f.Posts);
    }
    [Fact] public async Task Rejection_is_not_reported_as_success_or_reposted_in_the_same_request()
    {
        var f = new Fixture { RejectPost = true };
        await Assert.ThrowsAsync<MealPlanBillingSetupException>(() => f.Service().EnsureAsync()); Assert.Single(f.Posts); Assert.Empty(f.Rows);
    }
    [Fact] public async Task A_live_header_not_yet_in_reporting_prevents_duplicate_creation()
    {
        var f = new Fixture { DelayReads = 100 }; f.Rows[301] = Batch(301);
        await Assert.ThrowsAsync<MealPlanBillingSetupException>(() => f.Service().EnsureAsync()); Assert.Empty(f.Posts);
    }
    [Fact] public async Task A_repurposed_configured_id_is_not_written_or_hidden_by_a_new_batch()
    {
        var f = new Fixture(); f.Rows[300] = Batch(300) with { Comment = "Other charges" };
        await Assert.ThrowsAsync<MealPlanBillingSetupException>(() => f.Service().EnsureAsync()); Assert.Empty(f.Posts);
    }
    [Fact] public async Task Multiple_open_replacements_reuse_the_same_oldest_header_without_creating_more()
    {
        var f = new Fixture(); f.Rows[301] = Batch(301); f.Rows[302] = Batch(302);
        Assert.Equal(301,await f.Service().EnsureAsync());Assert.Equal(301,await f.Service().FindExistingAsync()); Assert.Empty(f.Posts);
    }
    [Theory] [InlineData("MealPlanTax:EnableProductionWrites", "true")]
    [InlineData("MealPlanTax:EnableNonProductionWrites", "false")]
    [InlineData("StudentInformationSystems:Providers:ThesisElements:Api:TenantHost", "el-nel.thesiscloud.com")]
    public async Task Mismatched_environments_never_contact_Elements(string setting, string value)
    {
        var f = new Fixture(); f.Settings[setting] = value;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service().EnsureAsync()); Assert.Equal(0, f.Calls);
    }
}
