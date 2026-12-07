using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace CampusFlow.StudentInformationSystems;

// Explicit maintenance only. Never run this in an assignment request: Elements
// may be about to populate an empty native header in another request.
public sealed class ElementsEmptyBatchCleanup
{
    private const string Prefix = "StudentInformationSystems:Providers:ThesisElements:Api:";
    private readonly IConfiguration _config;
    private readonly IMemoryCache _cache;
    private readonly IElementsHousingAssignmentWriter _guard;
    private readonly HttpClient _http;
    private readonly Func<int, CancellationToken, Task<bool>> _emptyReplica;

    public ElementsEmptyBatchCleanup(IConfiguration config, IMemoryCache cache,
        IElementsHousingAssignmentWriter guard, HttpClient http)
        : this(config, cache, guard, http, null) { }

    internal ElementsEmptyBatchCleanup(IConfiguration config, IMemoryCache cache,
        IElementsHousingAssignmentWriter guard, HttpClient http,
        Func<int, CancellationToken, Task<bool>>? emptyReplica)
    {
        _config = config; _cache = cache; _guard = guard; _http = http;
        _emptyReplica = emptyReplica ?? EmptyReplicaAsync;
    }

    public sealed record Header(int BatchMasterID, string BatchName, int SourceModuleID, string Comment);
    public sealed record Preview(string Revision, IReadOnlyList<Header> Headers);

    public async Task<Preview> PreviewAsync(CancellationToken ct = default)
    {
        _guard.EnsureWriteEnabled();
        var token = await ElementsHousingAuthentication.GetAsync(_config, _cache, _http, ct);
        var result = new List<Header>();
        foreach (var header in (await HeadersAsync(token, ct)).OrderBy(x => x.BatchMasterID))
            if (await _emptyReplica(header.BatchMasterID, ct) && await EmptyLiveAsync(header.BatchMasterID, token, ct))
                result.Add(header);
        var identity = JsonSerializer.Serialize(new { Host = _config[Prefix + "TenantHost"], Headers = result });
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))), result);
    }

    public async Task<int> ApplyAsync(string reviewedRevision, CancellationToken ct = default)
    {
        var current = await PreviewAsync(ct);
        if (string.IsNullOrWhiteSpace(reviewedRevision) || reviewedRevision != current.Revision)
            throw new InvalidOperationException("Empty batches changed. Review a fresh preview before cleanup.");
        var token = await ElementsHousingAuthentication.GetAsync(_config, _cache, _http, ct);
        var removed = 0;
        foreach (var header in current.Headers)
        {
            if (!(await HeadersAsync(token, ct)).Contains(header) ||
                !await _emptyReplica(header.BatchMasterID, ct) || !await EmptyLiveAsync(header.BatchMasterID, token, ct))
                throw new InvalidOperationException("A batch changed before cleanup. No populated batch will be deleted.");
            // This is the same endpoint and body used by the Elements billing UI.
            using var request = Request(HttpMethod.Delete, "/api/billing/batch/batch-detail", token);
            request.Content = new StringContent(JsonSerializer.Serialize(new {
                batchMasterID = header.BatchMasterID, batchName = header.BatchName, sourceModuleID = header.SourceModuleID
            }), Encoding.UTF8, "application/json");
            Exception? error = null;
            try { using var response = await _http.SendAsync(request, ct); await ReadAsync(response, ct); }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException) { error = e; }
            // A lost reply is read back, never followed by a blind second delete.
            if ((await HeadersAsync(token, ct)).Any(x => x.BatchMasterID == header.BatchMasterID))
                throw new InvalidOperationException("Empty batch cleanup was not confirmed; review before retrying.", error);
            removed++;
        }
        return removed;
    }

    private async Task<List<Header>> HeadersAsync(string token, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, "/api/billing/batch/list", token);
        using var response = await ElementsHousingAuthentication.SendAsync(_config, _cache, _http, request, ct);
        if ((await ReadAsync(response, ct))["data"] is not JsonArray rows)
            throw new InvalidOperationException("Elements omitted its batch list.");
        var result = new List<Header>();
        foreach (var row in rows.OfType<JsonObject>())
        {
            var comment = row["comment"]?.ToString();
            if (row["sourceModuleID"]?.ToString() != "15" ||
                comment is not ("Housing charges Rent and Security Deposit" or "Meal Plan Charges") ||
                !string.Equals(row["userID"]?.ToString(), _config[Prefix + "Username"], StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(row["batchMasterID"]?.ToString(), out var id) || id <= 0 ||
                string.IsNullOrWhiteSpace(row["batchName"]?.ToString()))
                throw new InvalidOperationException("Elements omitted a native batch identity.");
            result.Add(new(id, row["batchName"]!.ToString(), 15, comment));
        }
        return result;
    }

    private async Task<bool> EmptyLiveAsync(int id, string token, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"/api/billing/batch/student/billingbatch/{id}", token);
        using var response = await ElementsHousingAuthentication.SendAsync(_config, _cache, _http, request, ct);
        return (await ReadAsync(response, ct))["data"] is JsonArray rows && rows.Count == 0;
    }

    private async Task<bool> EmptyReplicaAsync(int id, CancellationToken ct)
    {
        await using var db = new SqlConnection(_config.GetConnectionString("ThesisElementsReadOnly"));
        await db.OpenAsync(ct);
        await using var query = new SqlCommand("""
            SELECT COUNT(*) FROM dbo.BatchMaster m
            WHERE m.BatchMasterID=@Batch AND m.Status='Open' AND m.SourceModuleID=15
              AND m.Comment IN ('Housing charges Rent and Security Deposit','Meal Plan Charges')
              AND NOT EXISTS (SELECT 1 FROM dbo.BillingBatch b WHERE b.BatchMasterID=m.BatchMasterID);
            """, db) { CommandTimeout = 20 };
        query.Parameters.AddWithValue("@Batch", id);
        return Convert.ToInt32(await query.ExecuteScalarAsync(ct)) == 1;
    }

    private HttpRequestMessage Request(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, _config[Prefix + "RegistrationBaseUrl"]!.TrimEnd('/') + path);
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("TenantHost", _config[Prefix + "TenantHost"]);
        request.Headers.Add("Module", "Billing");
        request.Headers.Add("Origin", "https://" + _config[Prefix + "TenantHost"]);
        request.Headers.Referrer = new Uri("https://" + _config[Prefix + "TenantHost"]);
        return request;
    }

    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject; }
        catch (JsonException) { root = null; }
        if (!response.IsSuccessStatusCode || root?["isSuccess"]?.GetValue<bool>() != true)
            throw new InvalidOperationException($"Elements rejected empty batch maintenance (HTTP {(int)response.StatusCode}).");
        return root;
    }
}
