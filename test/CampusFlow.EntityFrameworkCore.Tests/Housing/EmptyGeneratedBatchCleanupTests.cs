using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using CampusFlow.StudentInformationSystems;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Xunit;

namespace CampusFlow.Housing;

public sealed class EmptyGeneratedBatchCleanupTests
{
    private sealed class FakeApi : HttpMessageHandler
    {
        public JsonArray Headers = [Header(1), Header(2, 2), Header(3, owner:"staff"), Header(4, comment:"Other"), Header(5), Header(6)];
        public readonly List<int> Deletes = [];
        public bool LostReply;
        public bool Populated;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path=request.RequestUri!.AbsolutePath;
            JsonNode? data;
            if(path=="/api/Login/Authenticate") data=new JsonObject{["token"]="synthetic"};
            else if(request.Method==HttpMethod.Delete)
            {
                var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
                Assert.Equal("/api/billing/batch/batch-detail",path);
                Assert.Equal(15,body["sourceModuleID"]!.GetValue<int>());
                var id=body["batchMasterID"]!.GetValue<int>();
                Assert.Equal("Synthetic",body["batchName"]!.GetValue<string>());
                Deletes.Add(id);
                for(var i=Headers.Count-1;i>=0;i--)if(Headers[i]!["batchMasterID"]!.GetValue<int>()==id)Headers.RemoveAt(i);
                if(LostReply)throw new HttpRequestException("lost synthetic response");
                data=JsonValue.Create(true);
            }
            else if(path.EndsWith("/list")) data=Headers.DeepClone();
            else if(path.EndsWith("/5") || Populated) data=new JsonArray(new JsonObject{["billingBatchID"]=123});
            else data=new JsonArray();
            return new(HttpStatusCode.OK){Content=new StringContent(new JsonObject{["isSuccess"]=true,["data"]=data}.ToJsonString(),Encoding.UTF8,"application/json")};
        }
    }
    private static JsonObject Header(int id,int module=15,string owner="elements_api",string comment="Housing charges Rent and Security Deposit") =>
        new(){["batchMasterID"]=id,["batchName"]="Synthetic",["sourceModuleID"]=module,["userID"]=owner,["comment"]=comment};
    private static ElementsEmptyBatchCleanup Service(FakeApi api,Func<int,CancellationToken,Task<bool>>? empty=null)
    {
        var p="StudentInformationSystems:Providers:ThesisElements:Api:";
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            [p+"Username"]="elements_api",[p+"Password"]="synthetic",[p+"TenantHost"]="test.example",
            [p+"BaseUrl"]="https://test.example",[p+"RegistrationBaseUrl"]="https://test.example"}).Build();
        return new(config,new MemoryCache(new MemoryCacheOptions()),Substitute.For<IElementsHousingAssignmentWriter>(),new HttpClient(api),
            empty??((id,ct)=>Task.FromResult(id!=6)));
    }
    [Fact] public async Task Preview_excludes_shared_staff_owned_other_comments_and_either_populated_source()
    {
        var api=new FakeApi();var preview=await Service(api).PreviewAsync();
        Assert.Equal(1,Assert.Single(preview.Headers).BatchMasterID);Assert.Empty(api.Deletes);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Uses_supported_ui_body_once_and_confirms_a_lost_reply_without_retry(bool lostReply)
    {
        var api=new FakeApi{LostReply=lostReply};var service=Service(api);var preview=await service.PreviewAsync();
        Assert.Equal(1,await service.ApplyAsync(preview.Revision));Assert.Equal(new[]{1},api.Deletes);
        Assert.Equal(5,api.Headers.Count);
    }
    [Fact] public async Task Newly_populated_header_invalidates_the_preview_without_deleting_anything()
    {
        var api=new FakeApi();var service=Service(api);var preview=await service.PreviewAsync();api.Populated=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>service.ApplyAsync(preview.Revision));Assert.Empty(api.Deletes);
    }
    [Fact] public async Task Wrong_revision_never_sends_a_delete()
    {
        var api=new FakeApi();await Assert.ThrowsAsync<InvalidOperationException>(()=>Service(api).ApplyAsync("stale"));Assert.Empty(api.Deletes);
    }
}
