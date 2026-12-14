using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.StudentInformationSystems;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CampusFlow.EntityFrameworkCore.Tests.BillApprovals;

public class BillingRecalculationServiceTests
{
    private static string Job(string status = "Completed", int total = 1, int completed = 1, int succeeded = 1,
        int failed = 0, int id = 1014, string failedItems = "[]") =>
        System.Text.Json.JsonSerializer.Serialize(new { isSuccess = true, data = new {
            backgroundTaskId = id, status, total, completed, succeeded, failed,
            failedItems = JsonNode.Parse(failedItems) } });

    private sealed class Handler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path)> Calls { get; } = [];
        public JsonNode? Payload { get; private set; }
        public bool OfferRecalculate { get; set; } = true;
        public string Active { get; set; } = "{\"isSuccess\":true,\"data\":null}";
        public HttpStatusCode StartStatus { get; set; } = HttpStatusCode.Accepted;
        public string StartBody { get; set; } = Job("Pending", completed: 0, succeeded: 0);
        public Queue<string> Polls { get; } = new();
        public bool LoseStartResponse { get; set; }
        public bool Production { get; set; }
        public TaskCompletionSource? HoldFirstPost, FirstPostEntered, HoldChoices, ChoicesEntered, HoldFirstPoll, FirstPollEntered;
        public TaskCompletionSource? HoldStartBody, StartBodyEntered;
        public CancellationToken SubmissionToken;
        public int Posts => Calls.Count(x => x.Method == HttpMethod.Post);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request.Method, request.RequestUri!.AbsolutePath));
            var tenant = Production ? "el-nel.thesiscloud.com" : "el-np-nel.thesiscloud.com";
            Assert.Equal(tenant, request.Headers.GetValues("TenantHost").Single());
            if (request.RequestUri.AbsolutePath.EndsWith("Authenticate"))
            {
                Assert.Equal(Production ? "app-elm-prod-usc-integrationapi.azurewebsites.net" : "app-elm-nonprod-usc-integrationapi.azurewebsites.net", request.RequestUri.Host);
                return Response(HttpStatusCode.OK, "{\"data\":{\"token\":\"fake-token\"}}");
            }
            Assert.Equal(Production ? "el-usc-gateway.thesiscloud.com" : "np-usc-gateway.thesiscloud.com", request.RequestUri.Host);
            Assert.Equal("Billing", request.Headers.GetValues("Module").Single());
            Assert.Equal($"https://{tenant}", request.Headers.GetValues("Origin").Single());
            Assert.Equal($"https://{tenant}/", request.Headers.Referrer!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            if (request.RequestUri.AbsolutePath.EndsWith("names-select-items"))
            {
                if(HoldChoices is not null){ChoicesEntered?.TrySetResult();await HoldChoices.Task.WaitAsync(cancellationToken);}
                return Response(HttpStatusCode.OK, OfferRecalculate ? "{\"isSuccess\":true,\"data\":{\"authorizeActions\":[{\"uniqueId\":\"Recalculate\"}]}}" : "{\"isSuccess\":true,\"data\":{\"authorizeActions\":[]}}");
            }
            if (request.RequestUri.AbsolutePath.EndsWith("jobs/active")) return Response(HttpStatusCode.OK, Active);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/api/billing/authorize/jobs", request.RequestUri.AbsolutePath);
                SubmissionToken = cancellationToken;
                Payload = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                if (Posts == 1 && HoldFirstPost is not null)
                { FirstPostEntered?.TrySetResult(); await HoldFirstPost.Task.WaitAsync(cancellationToken); }
                if (LoseStartResponse) throw new HttpRequestException("Response lost after submission");
                if(HoldStartBody is not null)return new(StartStatus){Content=new DeferredContent(StartBody,StartBodyEntered!,HoldStartBody)};
                return Response(StartStatus, StartBody);
            }
            Assert.Equal("/api/billing/authorize/jobs/1014", request.RequestUri.AbsolutePath);
            if(HoldFirstPoll is not null){FirstPollEntered?.TrySetResult();await HoldFirstPoll.Task.WaitAsync(cancellationToken);}
            return Response(HttpStatusCode.OK, Polls.Count > 0 ? Polls.Dequeue() : Job());
        }
        private static HttpResponseMessage Response(HttpStatusCode status, string content) =>
            new(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
    }
    private sealed class DeferredContent(string payload,TaskCompletionSource entered,TaskCompletionSource release):HttpContent
    {
        protected override bool TryComputeLength(out long length){length=0;return false;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken cancellationToken)
        {entered.TrySetResult();await release.Task.WaitAsync(cancellationToken);await stream.WriteAsync(Encoding.UTF8.GetBytes(payload),cancellationToken);}
    }
    private static ThesisElementsBillingRecalculationService Service(Handler handler, bool enabled = true,
        Dictionary<string, string?>? overrides = null, IMemoryCache? cache = null, int maximumPolls = 2, TimeSpan? requestTimeout = null)
    {
        const string p = "StudentInformationSystems:Providers:ThesisElements:Api:";
        var values = new Dictionary<string, string?>
        {
            ["App:EnvironmentLabel"] = handler.Production ? "" : "NON-PRODUCTION",
            ["BillApproval:EnableBillingRecalculation"] = enabled.ToString(),
            [p + "BaseUrl"] = handler.Production ? "https://app-elm-prod-usc-integrationapi.azurewebsites.net" : "https://app-elm-nonprod-usc-integrationapi.azurewebsites.net",
            [p + "RegistrationBaseUrl"] = handler.Production ? "https://el-usc-gateway.thesiscloud.com" : "https://np-usc-gateway.thesiscloud.com",
            [p + "TenantHost"] = handler.Production ? "el-nel.thesiscloud.com" : "el-np-nel.thesiscloud.com",
            [p + "Username"] = "fake", [p + "Password"] = "fake"
        };
        foreach (var value in overrides ?? []) values[value.Key] = value.Value;
        return new(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), cache ?? new MemoryCache(new MemoryCacheOptions()),
            new HttpClient(handler), TimeSpan.Zero, maximumPolls, requestTimeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uses_gateway_job_and_requires_exact_student_term_operation_completion(bool production)
    {
        var handler = new Handler { Production = production };
        var id = Guid.NewGuid();
        await Service(handler).RecalculateAsync("10", "269", id);
        var student = Assert.Single(handler.Payload!["students"]!.AsArray())!;
        Assert.Equal("Recalculate", student["action"]!.GetValue<string>());
        Assert.Equal(10, student["studentUId"]!.GetValue<int>());
        Assert.Equal(269, student["termId"]!.GetValue<int>());
        Assert.Equal(id, student["operationId"]!.GetValue<Guid>());
        Assert.True(handler.Payload["checkFinAidLoad"]!.GetValue<bool>());
        Assert.Null(handler.Payload["gatewayHost"]);
        Assert.Equal(1, handler.Posts);
        Assert.DoesNotContain(handler.Calls, x => x.Path.EndsWith("authorize-student"));
        Assert.Equal("/api/billing/authorize/jobs/1014", handler.Calls.Last().Path);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Running")]
    [InlineData("InProgress")]
    public async Task Pending_is_polled_until_confirmed_and_never_counts_as_success_by_itself(string status)
    {
        var handler = new Handler();
        handler.Polls.Enqueue(Job(status, completed: 0, succeeded: 0));
        handler.Polls.Enqueue(Job());
        await Service(handler).RecalculateAsync("10", "269", Guid.NewGuid());
        Assert.Equal(1, handler.Posts);
        Assert.Equal(2, handler.Calls.Count(x => x.Path.EndsWith("/1014")));
    }

    [Fact]
    public async Task A_page_retry_resumes_the_same_pending_job_even_with_a_new_service_and_operation_id()
    {
        var handler = new Handler();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        handler.Polls.Enqueue(Job("Pending", completed: 0, succeeded: 0));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(handler, cache: cache, maximumPolls: 1).RecalculateAsync("10", "269", Guid.NewGuid()));
        await Service(handler, cache: cache).RecalculateAsync("10", "269", Guid.NewGuid());
        Assert.Equal(1, handler.Posts);
    }

    [Theory]
    [InlineData("Failed", 1, 1, 0, 1, 1014, "[]")]
    [InlineData("Interrupted", 1, 0, 0, 0, 1014, "[]")]
    [InlineData("Completed", 2, 2, 2, 0, 1014, "[]")]
    [InlineData("Completed", 1, 0, 1, 0, 1014, "[]")]
    [InlineData("Completed", 1, 1, 0, 0, 1014, "[]")]
    [InlineData("Completed", 1, 1, 1, 1, 1014, "[]")]
    [InlineData("Completed", 1, 1, 1, 0, 9999, "[]")]
    [InlineData("Completed", 1, 1, 1, 0, 1014, "[{\"error\":\"partial\"}]")]
    [InlineData("Completed", 1, 1, 1, 0, 1014, "null")]
    public async Task Failed_incomplete_unrelated_or_inconsistent_jobs_stop_approval_and_are_not_resubmitted(
        string status, int total, int completed, int succeeded, int failed, int jobId, string errors)
    {
        var handler = new Handler();
        var result = Job(status, total, completed, succeeded, failed, jobId, errors);
        handler.Polls.Enqueue(result); handler.Polls.Enqueue(result);
        var service = Service(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecalculateAsync("10", "269", Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecalculateAsync("10", "269", Guid.NewGuid()));
        Assert.Equal(1, handler.Posts);
    }

    [Fact]
    public async Task Another_accounts_bulk_job_does_not_block_a_separate_student_refresh()
    {
        var handler = new Handler { Active = Job("Running", total: 20, completed: 0, succeeded: 0) };
        await Service(handler).RecalculateAsync("10", "269", Guid.NewGuid());
        Assert.Equal(1, handler.Posts);
        Assert.DoesNotContain(handler.Calls,x=>x.Path.EndsWith("jobs/active"));
    }

    [Fact]
    public async Task Unrelated_active_job_metadata_is_not_required_to_start_and_confirm_our_own_job()
    {
        var handler = new Handler { Active = "{\"isSuccess\":true}" };
        await Service(handler).RecalculateAsync("10", "269", Guid.NewGuid());
        Assert.Equal(1, handler.Posts);
    }

    [Theory]
    [InlineData(202, false, false)]
    [InlineData(202, true, true)]
    public async Task Unconfirmed_submissions_are_never_retried_or_adopted(int status, bool validId, bool loseResponse)
    {
        var handler = new Handler { StartStatus = (HttpStatusCode)status, StartBody = validId ? Job() : "{\"isSuccess\":true,\"data\":null}", LoseStartResponse = loseResponse };
        var service = Service(handler);
        await Assert.ThrowsAnyAsync<Exception>(() => service.RecalculateAsync("10", "269", Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecalculateAsync("10", "269", Guid.NewGuid()));
        Assert.Equal(1, handler.Posts);
    }

    [Theory]
    [InlineData(400)] [InlineData(401)] [InlineData(403)] [InlineData(409)] [InlineData(422)]
    public async Task Explicitly_rejected_submissions_can_retry_without_a_permanent_unknown_state(int status)
    {
        var handler=new Handler{StartStatus=(HttpStatusCode)status};var service=Service(handler);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(()=>service.RecalculateAsync("10","269",Guid.NewGuid()));
        handler.StartStatus=HttpStatusCode.Accepted;
        await service.RecalculateAsync("10","269",Guid.NewGuid());
        Assert.Equal(2,handler.Posts);
    }

    [Theory] [InlineData(409)] [InlineData(429)]
    public async Task A_busy_vendor_response_is_retryable_and_never_becomes_an_unknown_or_successful_refresh(int status)
    {
        var handler=new Handler{StartStatus=(HttpStatusCode)status};var service=Service(handler);
        var error=await Assert.ThrowsAsync<BillRefreshBusyException>(()=>service.RecalculateAsync("10","269",Guid.NewGuid()));
        Assert.Equal(BillRefreshBusyException.StudentMessage,error.Message);Assert.Equal(1,handler.Posts);
        Assert.DoesNotContain(handler.Calls,c=>c.Path.EndsWith("jobs/1014"));
        handler.StartStatus=HttpStatusCode.Accepted;
        await service.RecalculateAsync("10","269",Guid.NewGuid());Assert.Equal(2,handler.Posts);
    }

    [Fact] public async Task Different_students_do_not_submit_overlapping_jobs_from_the_same_integration_account()
    {
        var handler=new Handler{HoldFirstPost=new(TaskCreationOptions.RunContinuationsAsynchronously),
            FirstPostEntered=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        var service=Service(handler);var first=service.RecalculateAsync("10","269",Guid.NewGuid());
        await handler.FirstPostEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var second=service.RecalculateAsync("11","269",Guid.NewGuid());
        try { Assert.Equal(1,handler.Posts); Assert.False(second.IsCompleted); }
        finally { handler.HoldFirstPost.TrySetResult(); }
        await Task.WhenAll(first,second);Assert.Equal(2,handler.Posts);
    }

    [Theory][InlineData(false)][InlineData(true)]
    public async Task Leaving_the_page_during_submission_records_the_job_and_a_concurrent_retry_resumes_without_resubmitting(bool production)
    {
        var handler=new Handler{Production=production,HoldFirstPost=new(TaskCreationOptions.RunContinuationsAsynchronously),FirstPostEntered=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        using var cache=new MemoryCache(new MemoryCacheOptions());using var caller=new CancellationTokenSource();
        var first=Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid(),caller.Token);
        await handler.FirstPostEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));Task retry;
        try
        {
            caller.Cancel();Assert.False(handler.SubmissionToken.IsCancellationRequested);Assert.False(first.IsCompleted);
            retry=Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid());
            Assert.False(retry.IsCompleted);Assert.Equal(1,handler.Posts);
        }
        finally{handler.HoldFirstPost.TrySetResult();}
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first);await retry;
        Assert.Equal(1,handler.Posts);Assert.Single(handler.Calls,c=>c.Path.EndsWith("/1014"));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Leaving_after_response_headers_does_not_discard_the_job_ID_in_a_delayed_body(bool production)
    {
        var handler=new Handler{Production=production,HoldStartBody=new(TaskCreationOptions.RunContinuationsAsynchronously),StartBodyEntered=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        using var cache=new MemoryCache(new MemoryCacheOptions());using var caller=new CancellationTokenSource();
        var first=Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid(),caller.Token);
        await handler.StartBodyEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try{caller.Cancel();Assert.False(handler.SubmissionToken.IsCancellationRequested);Assert.False(first.IsCompleted);}
        finally{handler.HoldStartBody.TrySetResult();}
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first);
        await Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid());Assert.Equal(1,handler.Posts);
    }
    [Fact]
    public async Task Cancellation_before_submission_makes_no_write_and_does_not_poison_a_retry()
    {
        var handler=new Handler{HoldChoices=new(TaskCreationOptions.RunContinuationsAsynchronously),ChoicesEntered=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        using var cache=new MemoryCache(new MemoryCacheOptions());using var caller=new CancellationTokenSource();
        var first=Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid(),caller.Token);
        await handler.ChoicesEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));caller.Cancel();
        try{await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first);Assert.Equal(0,handler.Posts);}
        finally{handler.HoldChoices.TrySetResult();}
        await Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid());Assert.Equal(1,handler.Posts);
    }
    [Fact]
    public async Task Cancellation_while_polling_retains_the_known_job_for_the_next_page()
    {
        var handler=new Handler{HoldFirstPoll=new(TaskCreationOptions.RunContinuationsAsynchronously),FirstPollEntered=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        using var cache=new MemoryCache(new MemoryCacheOptions());using var caller=new CancellationTokenSource();
        var first=Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid(),caller.Token);
        await handler.FirstPollEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));caller.Cancel();
        try{await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first);}
        finally{handler.HoldFirstPoll.TrySetResult();}
        await Service(handler,cache:cache).RecalculateAsync("10","269",Guid.NewGuid());Assert.Equal(1,handler.Posts);
    }
    [Fact]
    public async Task An_actual_submission_deadline_still_stops_and_never_blindly_repeats_the_write()
    {
        var handler=new Handler{HoldFirstPost=new(TaskCreationOptions.RunContinuationsAsynchronously),FirstPostEntered=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        using var cache=new MemoryCache(new MemoryCacheOptions());var service=Service(handler,cache:cache,requestTimeout:TimeSpan.FromSeconds(1));
        var first=service.RecalculateAsync("10","269",Guid.NewGuid());await handler.FirstPostEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(()=>first);
            var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>service.RecalculateAsync("10","269",Guid.NewGuid()));
            Assert.Contains("submission is unconfirmed",error.Message);Assert.Equal(1,handler.Posts);
        }
        finally{handler.HoldFirstPost.TrySetResult();}
    }

    [Fact]
    public async Task Missing_Recalculate_action_prevents_any_billing_write()
    {
        var handler = new Handler { OfferRecalculate = false };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(handler).RecalculateAsync("10", "269", Guid.NewGuid()));
        Assert.Equal(0, handler.Posts);
    }

    [Fact]
    public async Task A_later_review_refreshes_again_after_a_confirmed_completion()
    {
        var handler = new Handler(); var service = Service(handler);
        await service.RecalculateAsync("10", "269", Guid.NewGuid());
        await service.RecalculateAsync("10", "269", Guid.NewGuid());
        Assert.Equal(2, handler.Posts);
    }

    [Fact]
    public async Task Disabled_configuration_prevents_all_requests()
    {
        var handler = new Handler();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(handler, enabled: false).RecalculateAsync("10", "269", Guid.NewGuid()));
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("BaseUrl", "https://app-elm-prod-usc-integrationapi.azurewebsites.net")]
    [InlineData("RegistrationBaseUrl", "https://el-usc-gateway.thesiscloud.com")]
    [InlineData("TenantHost", "el-nel.thesiscloud.com")]
    [InlineData("RegistrationBaseUrl", "https://np-usc-gateway.thesiscloud.com/other")]
    [InlineData("RegistrationBaseUrl", "http://np-usc-gateway.thesiscloud.com")]
    public async Task Mixed_environment_or_invalid_gateway_configuration_prevents_all_requests(string name, string value)
    {
        var handler = new Handler();
        var overrides = new Dictionary<string, string?> { ["StudentInformationSystems:Providers:ThesisElements:Api:" + name] = value };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(handler, overrides: overrides).RecalculateAsync("10", "269", Guid.NewGuid()));
        Assert.Empty(handler.Calls);
    }
}
