using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Volo.Abp.DependencyInjection;

namespace CampusFlow.MealPlanTaxes;

public interface IElementsSharedMealPlanBatchProvider
{
    Task<int> EnsureAsync(CancellationToken ct = default);
    Task<int?> FindExistingAsync(CancellationToken ct = default);
}

// Batch headers are shared across students and terms. Only the supported Elements
// header API writes data here; assignments, charges and posted transactions are untouched.
public sealed class ElementsSharedMealPlanBatchProvider : IElementsSharedMealPlanBatchProvider, ITransientDependency
{
    internal const string Comment = "Meal Plan Charges";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly IConfiguration _config;
    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<IAsyncDisposable>> _lock;
    private readonly Func<int, CancellationToken, Task<SharedBillingBatchIdentity?>> _identity;
    private readonly Func<CancellationToken, Task> _delay;

    public ElementsSharedMealPlanBatchProvider(IConfiguration config)
    {
        _config = config; _http = Client; _lock = Lock; _identity = Identity;
        _delay = ct => Task.Delay(500, ct);
    }
    internal ElementsSharedMealPlanBatchProvider(IConfiguration config, HttpClient http,
        Func<CancellationToken, Task<IAsyncDisposable>> gate,
        Func<int, CancellationToken, Task<SharedBillingBatchIdentity?>> identity,
        Func<CancellationToken, Task> delay)
    { _config = config; _http = http; _lock = gate; _identity = identity; _delay = delay; }

    public async Task<int> EnsureAsync(CancellationToken ct = default)
    {
        MealPlanTaxEnvironment.Validate(_config);
        var configured = _config.GetValue<int>("MealPlans:SharedBatchMasterId");
        if (configured <= 0) throw new MealPlanBillingSetupException("A shared meal-plan batch must be configured.");
        // A database-wide transaction lock coordinates all requests and web instances.
        await using var gate = await _lock(ct);
        var token = await Token(ct);
        var existing = await Find(configured, token, ct);
        if (existing is not null) return existing.Value;

        Exception? sendError = null;
        try
        {
            await Send(HttpMethod.Post, "/api/billing/cashier-entry/batches/batch-master", token,
                new { campus = 0, comment = Comment, mod = 2, termBased = true }, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is (HttpRequestException or InvalidOperationException or TaskCanceledException or JsonException))
        { sendError = error; }
        // A failed reply can follow a committed POST. Read back only; never repeat it.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var created = await Find(configured, token, ct);
            if (created is not null) return created.Value;
            if (attempt < 9) await _delay(ct);
        }
        throw new MealPlanBillingSetupException("The shared meal-plan batch creation could not be confirmed. Try again shortly or contact Student Billing." +
            (sendError is null ? "" : " Elements did not confirm its response."));
    }

    public async Task<int?> FindExistingAsync(CancellationToken ct = default)
    {
        MealPlanTaxEnvironment.Validate(_config);
        var configured = _config.GetValue<int>("MealPlans:SharedBatchMasterId");
        if (configured <= 0) throw new MealPlanBillingSetupException("A shared meal-plan batch must be configured.");
        return await Find(configured, await Token(ct), ct);
    }

    private async Task<int?> Find(int configured, string token, CancellationToken ct)
    {
        var data = await Send(HttpMethod.Get, "/api/billing/cashier-entry/select-items", token, null, ct);
        var list = data["batchMasterList"] as JsonArray
            ?? throw new MealPlanBillingSetupException("Elements did not return the shared billing batch list.");
        var ids = list.OfType<JsonObject>().Where(x => x["comment"]?.GetValue<string>() == Comment)
            .Select(x => x["batchMasterID"]?.GetValue<int>() ?? 0).Distinct().ToList();
        if (ids.Any(x => x <= 0)) throw new MealPlanBillingSetupException("Elements returned an invalid shared meal-plan batch.");
        // Include the preferred ID to detect accidental repurposing, even if closed.
        var rows = new List<SharedBillingBatchIdentity>();
        foreach (var id in ids.Append(configured).Distinct())
        {
            SharedBillingBatchIdentity? row = null;
            for (var attempt = 0; attempt < 10; attempt++)
            {
                row = await _identity(id, ct);
                if (row is not null || !ids.Contains(id)) break;
                if (attempt < 9) await _delay(ct);
            }
            // A live header not yet replicated must never be mistaken for absence.
            if (row is null && ids.Contains(id))
                throw new MealPlanBillingSetupException("The shared meal-plan batch is still updating. Try again shortly.");
            if (row is not null) rows.Add(!ids.Contains(id) ? row with { Status = "Closed" } : row);
        }
        try
        {
            // Old preferred headers can be deleted after distribution. Reuse an
            // existing visible cashier header before ever creating another one.
            // A stable choice converges concurrent requests on one shared batch,
            // even when earlier versions or staff left several open headers.
            var existing = rows.Where(x => x.Comment == Comment && x.Status == "Open" && x.SourceModule == 2 && x.TermBased)
                .OrderBy(x => x.Id).FirstOrDefault();
            if (existing is not null) return existing.Id;
            SharedBillingBatchRules.Resolve(configured, Comment, rows, requireOpen: false);
            return null;
        }
        catch (InvalidOperationException error) { throw new MealPlanBillingSetupException(error.Message); }
    }

    private async Task<SharedBillingBatchIdentity?> Identity(int id, CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(_config.GetConnectionString("ThesisElementsReadOnly"))
        { ApplicationIntent = ApplicationIntent.ReadOnly };
        await using var connection = new SqlConnection(builder.ConnectionString); await connection.OpenAsync(ct);
        await using var command = new SqlCommand("SELECT Comment,Status,SourceModuleID,TermBased FROM dbo.BatchMaster WHERE BatchMasterID=@Id", connection);
        command.Parameters.AddWithValue("@Id", id);
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? new(id, row.GetString(0), row.GetString(1), row.GetInt32(2), Convert.ToBoolean(row.GetValue(3))) : null;
    }
    private async Task<IAsyncDisposable> Lock(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(_config.GetConnectionString("Default"));
        try
        {
            await connection.OpenAsync(ct);
            var transaction = await connection.BeginTransactionAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(534653,66)", connection, transaction);
            await command.ExecuteNonQueryAsync(ct);
            return connection; // Disposing rolls back the lock-only transaction and releases the lock.
        }
        catch { await connection.DisposeAsync(); throw; }
    }
    private string Setting(string key) => _config[MealPlanTaxEnvironment.ApiPath + key]
        ?? throw new InvalidOperationException("Elements meal-plan billing is not configured.");
    private async Task<string> Token(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Setting("BaseUrl").TrimEnd('/') + "/api/Login/Authenticate");
        request.Headers.Add("TenantHost", Setting("TenantHost"));
        request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(Setting("Username") + ":" + Setting("Password"))));
        using var response = await _http.SendAsync(request, ct);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!response.IsSuccessStatusCode || root?["isSuccess"]?.GetValue<bool>() != true || root["data"]?["token"]?.GetValue<string>() is not string token)
            throw new MealPlanBillingSetupException("Elements meal-plan batch authentication failed.");
        return token;
    }
    private async Task<JsonNode> Send(HttpMethod method, string route, string token, object? body, CancellationToken ct)
    {
        MealPlanTaxEnvironment.Validate(_config);
        using var request = new HttpRequestMessage(method, Setting("RegistrationBaseUrl").TrimEnd('/') + route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("TenantHost", Setting("TenantHost")); request.Headers.Add("Module", "Billing");
        request.Headers.Add("Origin", "https://" + Setting("TenantHost")); request.Headers.Referrer = new Uri("https://" + Setting("TenantHost"));
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct);
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!response.IsSuccessStatusCode || root?["isSuccess"]?.GetValue<bool>() != true || root["data"] is null)
            throw new MealPlanBillingSetupException("Elements did not confirm the shared meal-plan batch request.");
        return root["data"]!;
    }
}
