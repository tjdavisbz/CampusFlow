using System;
using System.Linq;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace CampusFlow.StudentInformationSystems;

public sealed class ThesisElementsBillingRecalculationService : IStudentInformationSystemBillingRecalculationService
{
    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromSeconds(90) };
    private const string Prefix = "StudentInformationSystems:Providers:ThesisElements:Api:";
    private readonly IConfiguration _configuration;
    private readonly IMemoryCache _cache;
    private readonly HttpClient _client;
    private readonly TimeSpan _pollInterval;
    private readonly int _maximumPolls;
    private readonly TimeSpan _requestTimeout;
    public StudentInformationSystemProvider Provider => StudentInformationSystemProvider.ThesisElements;
    public ThesisElementsBillingRecalculationService(IConfiguration configuration, IMemoryCache cache) : this(configuration, cache, SharedClient) { }
    internal ThesisElementsBillingRecalculationService(IConfiguration configuration, IMemoryCache cache, HttpClient client,
        TimeSpan? pollInterval = null, int maximumPolls = 30, TimeSpan? requestTimeout = null)
    { _configuration = configuration; _cache = cache; _client = client; _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1.5); _maximumPolls = maximumPolls; _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(45); }

    private sealed class RecalculationState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public int? JobId;
        public bool SubmissionUnconfirmed;
    }

    public async Task RecalculateAsync(string externalStudentId, string externalTermId, Guid operationId, CancellationToken cancellationToken = default)
    {
        if (!_configuration.GetValue<bool>("BillApproval:EnableBillingRecalculation"))
            throw new InvalidOperationException("Bill approval billing recalculation has not been enabled for this environment.");
        if (!int.TryParse(externalStudentId, out var student) || student <= 0 || !int.TryParse(externalTermId, out var term) || term <= 0 || operationId == Guid.Empty)
            throw new ArgumentException("Recalculation requires valid student, term and operation identifiers.");
        var integration = ValidRoot("BaseUrl");
        var gateway = ValidRoot("RegistrationBaseUrl");
        var nonprod = string.Equals(_configuration["App:EnvironmentLabel"], "NON-PRODUCTION", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(_configuration["ASPNETCORE_ENVIRONMENT"], "Staging", StringComparison.OrdinalIgnoreCase);
        if (!string.Equals(integration.Host, nonprod ? "app-elm-nonprod-usc-integrationapi.azurewebsites.net" : "app-elm-prod-usc-integrationapi.azurewebsites.net", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(gateway.Host, nonprod ? "np-usc-gateway.thesiscloud.com" : "el-usc-gateway.thesiscloud.com", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Setting("TenantHost"), nonprod ? "el-np-nel.thesiscloud.com" : "el-nel.thesiscloud.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Billing recalculation endpoints must all belong to the configured Elements environment.");

        // Keep the exact job across page refreshes. Never resubmit an unknown POST outcome,
        // or claim another student's job is this student's completed recalculation.
        var stateKey = $"Elements:BillingRecalculationJob:{gateway.Host}:{Setting("TenantHost")}:{student}:{term}";
        RecalculationState state;
        lock (_cache)
        {
            if (!_cache.TryGetValue(stateKey, out RecalculationState? cached) || cached is null)
                _cache.Set(stateKey, cached = new RecalculationState());
            state = cached;
        }
        SemaphoreSlim integrationGate;
        lock (_cache)
        {
            var key = $"Elements:BillingRecalculationGate:{gateway.Host}:{Setting("TenantHost")}:{Setting("Username")}";
            if (!_cache.TryGetValue(key, out SemaphoreSlim? existing) || existing is null)
                _cache.Set(key, existing = new SemaphoreSlim(1,1));
            integrationGate = existing;
        }
        await state.Gate.WaitAsync(cancellationToken);
        var started = Stopwatch.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_requestTimeout);
        var token = deadline.Token;
        var ownsIntegrationGate = false;
        try
        {
            if (state.SubmissionUnconfirmed)
                throw new InvalidOperationException("The billing recalculation submission is unconfirmed. Student Billing must reconcile it before retrying.");
            // Avoid overlapping authorization jobs for this integration account.
            // Never adopt another student's or a bulk job as our refresh.
            await integrationGate.WaitAsync(token);
            ownsIntegrationGate = true;
            var bearer = await AuthenticateAsync(integration, token);
            if (state.JobId is null)
            {
                using var choices = Request(HttpMethod.Get, new Uri(gateway, "api/billing/authorize/names-select-items"), bearer);
                var choiceBody = await ReadAsync(choices, token);
                if (choiceBody?["data"]?["authorizeActions"]?.AsArray().Any(x => x?["uniqueId"]?.GetValue<string>() == "Recalculate") != true)
                    throw new InvalidOperationException("Elements did not offer the Recalculate billing action.");
                // The active-job endpoint describes the integration account's latest
                // bulk job, not this student's refresh. It can remain InProgress
                // with failed items and used to block every other student's bill.
                // Submit a separate job and track only its returned identifier.
                using var request = Request(HttpMethod.Post, new Uri(gateway, "api/billing/authorize/jobs"), bearer);
                request.Content = new StringContent(JsonSerializer.Serialize(new
                {
                    students = new[] { new { studentUId = student, termId = term, effectiveDate = DateTime.UtcNow, action = "Recalculate", operationId } },
                    checkFinAidLoad = true
                }), Encoding.UTF8, "application/json");
                // Do not begin a write if the page has already left. Once submission
                // starts, finish receiving its job ID even if the browser disconnects.
                // Keep the original overall time budget; a lost/invalid response still
                // remains unconfirmed and must never trigger a blind second POST.
                token.ThrowIfCancellationRequested();
                var remaining = _requestTimeout - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) throw new OperationCanceledException(token);
                using var submissionDeadline = new CancellationTokenSource(remaining);
                var submissionToken = submissionDeadline.Token;
                state.SubmissionUnconfirmed = true;
                using var result = await _client.SendAsync(request, submissionToken);
                if (result.StatusCode != HttpStatusCode.Accepted && result.StatusCode != HttpStatusCode.OK)
                {
                    // An explicit client rejection did not accept a job. Do not
                    // permanently poison this student's next attempt as unknown.
                    if ((int)result.StatusCode is >= 400 and < 500 && result.StatusCode != HttpStatusCode.RequestTimeout)
                        state.SubmissionUnconfirmed = false;
                    if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests)
                        throw new BillRefreshBusyException();
                    throw new InvalidOperationException($"Elements did not confirm the billing job submission (HTTP {(int)result.StatusCode}). Student Billing must reconcile it before retrying.");
                }
                var body = JsonNode.Parse(await result.Content.ReadAsStringAsync(submissionToken));
                if (body?["isSuccess"]?.GetValue<bool>() != true || body?["data"]?["backgroundTaskId"]?.GetValue<int>() is not > 0)
                    throw new InvalidOperationException("Elements accepted the billing request without a confirmed job identifier. Approval was stopped.");
                state.JobId = body["data"]!["backgroundTaskId"]!.GetValue<int>();
                state.SubmissionUnconfirmed = false;
            }
            // The next request can resume this exact job after the original page leaves.
            token.ThrowIfCancellationRequested();
            for (var poll = 0; poll < _maximumPolls; poll++)
            {
                using var status = Request(HttpMethod.Get, new Uri(gateway, $"api/billing/authorize/jobs/{state.JobId}"), bearer);
                var job = (await ReadAsync(status, token))?["data"];
                if (job?["backgroundTaskId"]?.GetValue<int>() != state.JobId || job?["total"]?.GetValue<int>() != 1)
                    throw new InvalidOperationException("Elements returned an unrelated or invalid billing job. Approval was stopped.");
                if (job?["status"]?.GetValue<string>() == "Completed" &&
                    job["completed"]?.GetValue<int>() == 1 && job["succeeded"]?.GetValue<int>() == 1 &&
                    job["failed"]?.GetValue<int>() == 0 && job["failedItems"] is JsonArray { Count: 0 })
                {
                    state.JobId = null; // A later review must refresh again, including any intervening course/meal changes.
                    return;
                }
                if (job?["status"]?.GetValue<string>() is not ("Pending" or "Running" or "InProgress") ||
                    job["failed"]?.GetValue<int>() != 0 || job["failedItems"] is not JsonArray { Count: 0 })
                    throw new InvalidOperationException($"Elements billing job {state.JobId} did not complete safely. Student Billing must reconcile it before retrying.");
                if (poll + 1 < _maximumPolls) await Task.Delay(_pollInterval, token);
            }
            throw new InvalidOperationException($"Elements billing job {state.JobId} is still processing. Approval must wait.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (!ownsIntegrationGate) throw new BillRefreshBusyException();
            throw new InvalidOperationException("The billing refresh has not been confirmed. Approval must wait; no additional billing job was submitted.");
        }
        finally { if (ownsIntegrationGate) integrationGate.Release(); state.Gate.Release(); }
    }

    private async Task<string> AuthenticateAsync(Uri root, CancellationToken cancellationToken)
    {
        var cacheKey = $"Elements:BillingRecalculation:{root.Host}:{Setting("TenantHost")}";
        if (_cache.TryGetValue(cacheKey, out string? token) && !string.IsNullOrWhiteSpace(token)) return token;
        using var auth = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/Login/Authenticate"));
        auth.Headers.Add("TenantHost", Setting("TenantHost"));
        auth.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Setting("Username")}:{Setting("Password")}")));
        using var response = await _client.SendAsync(auth, cancellationToken);
        response.EnsureSuccessStatusCode();
        token = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))?["data"]?["token"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("Elements billing authentication failed.");
        _cache.Set(cacheKey, token, TimeSpan.FromMinutes(10));
        return token;
    }

    private async Task<JsonNode?> ReadAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var response = await _client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        if (body?["isSuccess"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("Elements did not confirm the billing job lookup. Approval was stopped.");
        return body;
    }

    private HttpRequestMessage Request(HttpMethod method, Uri uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("TenantHost", Setting("TenantHost"));
        request.Headers.Add("Module", "Billing");
        request.Headers.Add("Origin", $"https://{Setting("TenantHost")}");
        request.Headers.Referrer = new Uri($"https://{Setting("TenantHost")}");
        return request;
    }
    private Uri ValidRoot(string name)
    {
        var root = new Uri(Setting(name).TrimEnd('/') + "/");
        if (root.Scheme != Uri.UriSchemeHttps || !root.IsDefaultPort || root.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(root.Query) || !string.IsNullOrEmpty(root.Fragment) || !string.IsNullOrEmpty(root.UserInfo))
            throw new InvalidOperationException("The billing integration URL is invalid.");
        return root;
    }
    private string Setting(string name) => _configuration[Prefix + name] ?? throw new InvalidOperationException($"Missing Elements API setting '{name}'.");
}
