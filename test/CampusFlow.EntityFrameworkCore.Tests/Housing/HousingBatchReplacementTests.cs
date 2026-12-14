using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using CampusFlow.StudentInformationSystems;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Xunit;
using Entry = CampusFlow.StudentInformationSystems.ElementsHousingBillingWriter.BatchEntry;

namespace CampusFlow.EntityFrameworkCore.Tests.Housing;

public class HousingBatchReplacementTests
{
    private static Entry Row(int id, int term = 269) => new(id, 200, "", 137, 2500, 10, term, 8047, "Housing");
    private static readonly HousingChargeLine[] Desired = [new("Housing — Savell", 137, 1700, 8047), new("Single Room", 243, 850, 0)];

    [Theory]
    [InlineData("blank")][InlineData("manual")][InlineData("foreign-reference")]
    [InlineData("unknown-document")][InlineData("credit")][InlineData("zero")][InlineData("duplicates")]
    public async Task Every_existing_line_is_replaced_without_import_or_reference_requirements(string kind)
    {
        var original = kind switch
        {
            "manual" => Row(1) with { Reference = "MANUAL", Description = "Adjustment" },
            "foreign-reference" => Row(1) with { Reference = "CFH-268-999-BASE" },
            "unknown-document" => Row(1) with { TransactionDocumentId = 999, AccountsReceivableTypeId = 1 },
            "credit" => Row(1) with { Amount = -100 },
            "zero" => Row(1) with { Amount = 0 },
            _ => Row(1)
        };
        using var fixture = new Fixture([original, Row(2, 268)]);
        if (kind == "duplicates") fixture.Handler.Rows.Add(original with { Id = 3 });
        await fixture.Writer.ReconcileAsync(10, 269, Desired, [137, 243]);
        Assert.Equal(Desired.Sum(x => x.Amount), fixture.Handler.Rows.Where(x => x.TermCalendarId == 269).Sum(x => x.Amount));
        Assert.True(ElementsHousingBillingWriter.MatchesDesired(fixture.Handler.Rows.Where(x => x.TermCalendarId == 269).ToList(), Desired, 269, 10));
        Assert.Equal(Row(2, 268), fixture.Handler.Rows.Single(x => x.TermCalendarId == 268));
        Assert.Contains("DELETE:1", fixture.Handler.Writes);
        Assert.Equal("POST", fixture.Handler.Writes[^1]);
        // A verified result is retained without deleting/reposting its charges.
        var writes=fixture.Handler.Writes.Count;
        await fixture.Writer.ReconcileAsync(10, 269, Desired, [137, 243]);
        Assert.Equal(2, fixture.Handler.Rows.Count(x => x.TermCalendarId == 269));
        Assert.Equal(writes,fixture.Handler.Writes.Count);
    }

    [Fact]
    public async Task Removing_housing_clears_all_target_term_lines_and_preserves_other_terms()
    {
        using var fixture = new Fixture([Row(1), Row(2) with { Reference = "Manual", TransactionDocumentId = 999, Amount = -50 }, Row(3, 268)]);
        await fixture.Writer.VerifyCanReconcileAsync(10, 269, [137, 243]);
        Assert.Empty(fixture.Handler.Writes);
        await fixture.Writer.ReconcileAsync(10, 269, [], [137, 243]);
        Assert.Equal(Row(3, 268), Assert.Single(fixture.Handler.Rows));
        Assert.Equal(new[] { "DELETE:1", "DELETE:2" }, fixture.Handler.Writes);
        await fixture.Writer.ReconcileAsync(10, 269, [], [137, 243]);
        Assert.Equal(2, fixture.Handler.Writes.Count);
    }

    [Fact]
    public async Task Failed_delete_is_not_retried_and_never_followed_by_new_charges()
    {
        using var fixture = new Fixture([Row(1), Row(2)]);
        fixture.Handler.FailDelete = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Writer.ReconcileAsync(10, 269, Desired, [137, 243]));
        Assert.Equal(new[] { "DELETE:1" }, fixture.Handler.Writes);
        Assert.Equal(2, fixture.Handler.Rows.Count);
    }

    [Fact]
    public async Task Incomplete_creation_can_be_resubmitted_without_duplicates()
    {
        using var fixture = new Fixture([Row(1)]);
        fixture.Handler.FailPostNumber = 2;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Writer.ReconcileAsync(10, 269, Desired, [137, 243]));
        Assert.Single(fixture.Handler.Rows);
        fixture.Handler.FailPostNumber = 0;
        await fixture.Writer.ReconcileAsync(10, 269, Desired, [137, 243]);
        Assert.True(ElementsHousingBillingWriter.MatchesDesired(fixture.Handler.Rows, Desired, 269, 10));
    }

    [Theory][InlineData("student")][InlineData("batch")][InlineData("id")][InlineData("duplicate-id")]
    public async Task Api_scope_errors_stop_before_any_write(string kind)
    {
        var row = kind switch { "student" => Row(1) with { StudentUid = 11 }, "batch" => Row(1) with { BatchMasterId = 201 }, "id" => Row(1) with { Id = 0 }, _ => Row(1) };
        using var fixture = new Fixture(kind == "duplicate-id" ? [row, row] : [row]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Writer.ReconcileAsync(10, 269, Desired, [137, 243]));
        Assert.Empty(fixture.Handler.Writes);
    }

    [Fact]
    public async Task Readback_must_confirm_the_entire_calculated_result()
    {
        using var fixture = new Fixture([Row(1)]);
        fixture.Handler.CorruptPost = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Writer.ReconcileAsync(10, 269, Desired, [137, 243]));
    }

    [Fact]
    public async Task Review_includes_every_line_and_reviewed_replacement_uses_the_same_policy()
    {
        using var fixture = new Fixture([Row(1), Row(2) with { TransactionDocumentId = 999, Amount = -50 }]);
        var review = await fixture.Writer.ReviewAsync(10, 269, Desired, [137, 243]);
        Assert.Equal(2450, review.CurrentAmount);
        await fixture.Writer.ReconcileReviewedAsync(10, 269, Desired, [137, 243], review.Revision);
        Assert.True(ElementsHousingBillingWriter.MatchesDesired(fixture.Handler.Rows, Desired, 269, 10));
    }

    [Theory][InlineData(137)][InlineData(0)]
    public async Task Vendor_conversion_rent_without_a_term_is_removed_while_other_students_and_terms_remain(int document)
    {
        var vendor = Row(2) with { BatchMasterId=201, TermCalendarId=0, TransactionDocumentId=document, AccountsReceivableTypeId=0, Description="Rent Per Person", Amount=100 };
        var otherTerm = vendor with { Id=3, TermCalendarId=268 };
        var otherStudent = vendor with { Id=4, StudentUid=11 };
        using var fixture = new Fixture([Row(1),vendor,otherTerm,otherStudent], generatedRent:true);
        await fixture.Writer.ReconcileAsync(10,269,[],[137,243]);
        Assert.Equal(new[]{otherTerm,otherStudent},fixture.Handler.Rows);
        Assert.Equal(new[]{"DELETE:1","DELETE:2"},fixture.Handler.Writes);
    }

    [Fact]
    public async Task Correct_CampusFlow_charges_are_not_reposted_but_vendor_generated_rent_is_still_removed()
    {
        var desired=Desired.Select((x,i)=>new Entry(10+i,200,i==0?"CFH-269-10-BASE":"CFH-269-10-SINGLE",x.TransactionDocumentId,x.Amount,10,269,x.AccountsReceivableTypeId,x.Description)).ToList();
        var vendor=Row(2) with {BatchMasterId=201,TermCalendarId=0,AccountsReceivableTypeId=0,Description="Rent Per Person"};
        using var fixture=new Fixture(desired.Concat(new[]{vendor}),generatedRent:true);
        await fixture.Writer.ReconcileAsync(10,269,Desired,[137,243]);
        Assert.Equal(new[]{"DELETE:2"},fixture.Handler.Writes);Assert.Equal(desired,fixture.Handler.Rows);
    }

    [Fact]
    public async Task Batch_metadata_is_looked_up_once_per_run_but_refreshes_for_the_next_run()
    {
        using var f=new Fixture([]);
        using(f.Writer.BeginRun())
        {
            await f.Writer.ReconcileAsync(10,269,Desired,[137,243]);
            await f.Writer.ReconcileAsync(10,269,Desired,[137,243]);
            Assert.Equal(1,f.BatchResolves);Assert.Equal(1,f.GeneratedBatchSearches);
        }
        using(f.Writer.BeginRun())await f.Writer.ReconcileAsync(10,269,Desired,[137,243]);
        Assert.Equal(2,f.BatchResolves);Assert.Equal(2,f.GeneratedBatchSearches);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly HttpClient _client;
        internal int BatchResolves,GeneratedBatchSearches;
        internal readonly Handler Handler;
        internal readonly ElementsHousingBillingWriter Writer;
        internal Fixture(IEnumerable<Entry> rows, bool generatedRent = false)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StudentInformationSystems:Providers:ThesisElements:Api:RegistrationBaseUrl"] = "https://elements.example.test",
                ["StudentInformationSystems:Providers:ThesisElements:Api:TenantHost"] = "elements.example.test"
            }).Build();
            _cache.Set(ElementsHousingAuthentication.Key(config), "test-token");
            Handler = new(rows) { FilterBatches = generatedRent }; _client = new(Handler);
            Writer = new(config, _cache, Substitute.For<IElementsHousingAssignmentWriter>(), _client,
                _ => {BatchResolves++;return Task.FromResult(200);}, (_, _, _) => {GeneratedBatchSearches++;return Task.FromResult<IReadOnlyList<int>>(generatedRent ? [201] : []);});
        }
        public void Dispose() { _client.Dispose(); _cache.Dispose(); }
    }

    private sealed class Handler(IEnumerable<Entry> entries) : HttpMessageHandler
    {
        internal readonly List<Entry> Rows = entries.ToList();
        internal readonly List<string> Writes = [];
        internal bool FailDelete, CorruptPost, FilterBatches;
        internal int FailPostNumber;
        private int _postCount, _nextId = 100;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
                return Response(new { batchEntriesList = Rows.Where(x => !FilterBatches ||
                    x.BatchMasterId == int.Parse(request.RequestUri!.Segments[^1]) && x.StudentUid == int.Parse(request.RequestUri.Segments[^2].Trim('/'))).Select(x => new { billingBatchID = x.Id, batchMasterID = x.BatchMasterId, refNo = x.Reference, transDOCID = x.TransactionDocumentId, amount = x.Amount, studentUID = x.StudentUid, termCalendarID = x.TermCalendarId, arTypeID = x.AccountsReceivableTypeId, description = x.Description }) });
            if (request.Method == HttpMethod.Delete)
            {
                var id = int.Parse(request.RequestUri!.Segments[^1]); Writes.Add("DELETE:" + id);
                if (FailDelete) return new(HttpStatusCode.BadGateway) { Content = new StringContent("{}") };
                Rows.RemoveAll(x => x.Id == id); return Response(true);
            }
            Assert.Equal(HttpMethod.Post, request.Method); Writes.Add("POST");
            if (++_postCount == FailPostNumber) return new(HttpStatusCode.BadGateway) { Content = new StringContent("{}") };
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            var row = new Entry(++_nextId, body["batchMasterID"]!.GetValue<int>(), body["refNo"]!.GetValue<string>(), body["transDocID"]!.GetValue<int>(), body["amount"]!.GetValue<decimal>(), body["studentID"]!.GetValue<int>(), body["termID"]!.GetValue<int>(), body["arTypeID"]!.GetValue<int>(), body["description"]!.GetValue<string>());
            Rows.Add(CorruptPost ? row with { Amount = 1 } : row); return Response(row.Id);
        }
        private static HttpResponseMessage Response(object data) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { isSuccess = true, data })) };
    }
}
