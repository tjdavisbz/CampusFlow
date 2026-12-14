using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace CampusFlow.StudentInformationSystems;

// Authentication and failed reads can be retried; assignment and financial writes cannot.
internal static class ElementsHousingAuthentication
{
    private const string Prefix="StudentInformationSystems:Providers:ThesisElements:Api:";
    private static readonly ConditionalWeakTable<IMemoryCache,SemaphoreSlim> Gates=new();
    internal static string Key(IConfiguration cfg)=>"ThesisElements:Housing:Token:"+cfg[Prefix+"BaseUrl"]+":"+cfg[Prefix+"TenantHost"]+":"+cfg[Prefix+"Username"];
    internal static async Task<string> GetAsync(IConfiguration cfg,IMemoryCache cache,HttpClient client,CancellationToken ct)
    {
        var key=Key(cfg);
        if(cache.TryGetValue(key,out string? cached)&&!string.IsNullOrWhiteSpace(cached))return cached;
        var gate=Gates.GetValue(cache,_=>new SemaphoreSlim(1,1));await gate.WaitAsync(ct);
        try
        {
            if(cache.TryGetValue(key,out cached)&&!string.IsNullOrWhiteSpace(cached))return cached;
            for(var attempt=0;attempt<3;attempt++)
            {
                using var request=new HttpRequestMessage(HttpMethod.Get,cfg[Prefix+"BaseUrl"]!.TrimEnd('/')+"/api/Login/Authenticate");
                request.Headers.Add("TenantHost",cfg[Prefix+"TenantHost"]);
                request.Headers.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(cfg[Prefix+"Username"]+":"+cfg[Prefix+"Password"])));
                using var response=await client.SendAsync(request,ct);
                var status=(int)response.StatusCode;
                if(attempt<2&&status is 408 or 429 or 500 or 502 or 503 or 504)
                {await Task.Delay(TimeSpan.FromMilliseconds(250*(attempt+1)),ct);continue;}
                if(!response.IsSuccessStatusCode)throw new InvalidOperationException($"Elements housing authentication failed (HTTP {status}). No housing write was retried.");
                JsonNode? body;
                try{body=JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));}
                catch(System.Text.Json.JsonException){throw new InvalidOperationException("Elements returned an invalid housing authentication response.");}
                var token=body?["data"]?["token"]?.GetValue<string>();
                if(string.IsNullOrWhiteSpace(token)||body?["isSuccess"]?.GetValue<bool>()==false)
                    throw new InvalidOperationException("Elements did not return a housing authentication token.");
                cache.Set(key,token,TimeSpan.FromMinutes(5));return token;
            }
            throw new InvalidOperationException("Elements housing authentication is temporarily unavailable.");
        }
        finally{gate.Release();}
    }
    internal static async Task<HttpResponseMessage> SendAsync(IConfiguration cfg,IMemoryCache cache,HttpClient client,HttpRequestMessage request,CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get)
        {
            var writeResponse = await client.SendAsync(request,ct);
            if (writeResponse.StatusCode == HttpStatusCode.Unauthorized) cache.Remove(Key(cfg));
            return writeResponse;
        }
        var refreshed = false;
        var bearer = request.Headers.Authorization;
        for (var attempt = 0; ; attempt++)
        {
            using var read = new HttpRequestMessage(HttpMethod.Get,request.RequestUri);
            foreach(var header in request.Headers)
                if(!header.Key.Equals("Authorization",StringComparison.OrdinalIgnoreCase))read.Headers.TryAddWithoutValidation(header.Key,header.Value);
            read.Headers.Authorization = bearer;
            HttpResponseMessage response;
            try { response = await client.SendAsync(read,ct); }
            catch (HttpRequestException) when(attempt < 2)
            { await Task.Delay(TimeSpan.FromMilliseconds(250*(attempt+1)),ct); continue; }
            if(response.StatusCode == HttpStatusCode.Unauthorized)
            {
                cache.Remove(Key(cfg));
                if(!refreshed)
                {
                    response.Dispose();
                    bearer = new AuthenticationHeaderValue("Bearer",await GetAsync(cfg,cache,client,ct));
                    refreshed = true;
                    continue;
                }
            }
            if(attempt < 2 && (int)response.StatusCode is 408 or 429 or 500 or 502 or 503 or 504)
            {
                response.Dispose();
                await Task.Delay(TimeSpan.FromMilliseconds(250*(attempt+1)),ct);
                continue;
            }
            return response;
        }
    }
}
