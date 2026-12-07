using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using CampusFlow.StudentInformationSystems;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;
using Xunit;
using Allocation=CampusFlow.StudentInformationSystems.ElementsHousingAssignmentWriter.ExistingAllocation;
namespace CampusFlow.EntityFrameworkCore.Tests.Housing;
public class HousingAssignmentReplacementTests
{
    [Fact]public async Task All_existing_rooms_and_reinitialized_history_are_cleared_only_for_the_selected_student_and_period()
    {
        var http=new Handler();http.Rows.AddRange([new(10,2,31),new(10,2,32),new(10,1,31),new(11,2,31)]);
        var writer=Writer(http);await writer.ClearAssignmentsAsync(10,2);
        Assert.Equal(new[]{"deallocate:10:2:31","deallocate:10:2:32"},http.Writes);
        Assert.Equal(new[]{new Resident(10,1,31),new Resident(11,2,31)},http.Rows);
    }
    [Fact]public async Task Already_absent_housing_is_an_idempotent_success()
    {
        var http=new Handler();var writer=Writer(http);await writer.ClearAssignmentsAsync(10,2);await writer.ClearAssignmentsAsync(10,2);Assert.Empty(http.Writes);
    }
    [Fact]public async Task Live_assignment_arriving_before_replica_readback_is_also_cleared()
    {
        var http=new Handler();http.Rows.Add(new(10,2,32));await Writer(http,replicaLag:true).ClearAssignmentsAsync(10,2);
        Assert.Empty(http.Rows);Assert.Equal(new[]{"deallocate:10:2:32"},http.Writes);
    }
    [Fact]public async Task Duplicate_replica_rows_do_not_cause_repeated_deallocations()
    {
        var http=new Handler();http.Rows.Add(new(10,2,31));await Writer(http,duplicate:true).ClearAssignmentsAsync(10,2);
        Assert.Single(http.Writes);Assert.Empty(http.Rows);
    }
    [Fact]public async Task Migrated_residents_are_cleared_without_matching_a_CampusFlow_old_room_or_import_billing_evidence()
    {
        var http=new Handler{Migrated=true};http.Rows.Add(new(10,2,90));
        await Writer(http).ClearAssignmentsAsync(10,2);
        Assert.Equal(new[]{"deallocate:10:2:90","assign:10:2:31","deallocate:10:2:31"},http.Writes);
        Assert.Empty(http.Rows);Assert.True(http.MarkerCreated);
    }
    [Fact]public async Task A_failed_deallocation_is_not_replayed_or_followed_by_an_assignment()
    {
        var http=new Handler{Fail=true};http.Rows.Add(new(10,2,31));
        await Assert.ThrowsAsync<HousingRequestException>(()=>Writer(http).ClearAssignmentsAsync(10,2));
        Assert.Single(http.Writes);Assert.Single(http.Rows);
    }
    [Fact]public async Task A_recovered_commuter_can_be_removed_and_a_later_clear_does_not_resurrect_it()
    {
        var http=new Handler { RecoveredCommuter=true };var writer=Writer(http);
        Assert.Equal(("Commuter","101"),await writer.GetEffectiveAssignedRoomAsync(10,2));
        await writer.ClearAssignmentsAsync(10,2);
        Assert.Equal(new[]{"assign:10:2:31","deallocate:10:2:31"},http.Writes);
        Assert.Null(await writer.GetEffectiveAssignedRoomAsync(10,2));
        await writer.ClearAssignmentsAsync(10,2);Assert.Equal(2,http.Writes.Count);
    }
    [Fact]public async Task Clear_then_assign_installs_the_requested_target_and_can_be_repeated()
    {
        var http=new Handler();http.Rows.Add(new(10,2,32));var writer=Writer(http);
        for(int i=0;i<2;i++){await writer.ClearAssignmentsAsync(10,2);await writer.AssignAsync(10,2,31);Assert.Equal(("Savell Hall","101"),await writer.GetEffectiveAssignedRoomAsync(10,2));}
        Assert.Equal(new Resident(10,2,31),Assert.Single(http.Rows));
    }
    private static ElementsHousingAssignmentWriter Writer(Handler http,bool replicaLag=false,bool duplicate=false)
    {
        var config=HousingCapacityWriterTests.Config();var source=Substitute.For<IElementsMigratedHousingReader>();
        source.ReadForPeriodAsync(2,Arg.Any<CancellationToken>()).Returns(_=>new ResidentialHousingImport{PeriodId=2,TermCalendarId=269,PeriodName="Spring 2027",Assignments=http.Migrated&&!http.MarkerCreated?[new(10,31,100,200,"Savell Hall","101","Test")]:[],RecoveredCommuters=http.RecoveredCommuter&&!http.MarkerCreated?[new(10,31,200,"Commuter","101","Test")]:[]});
        source.ReadForStudentInPeriodAsync(2,Arg.Any<int>(),Arg.Any<CancellationToken>()).Returns(_=>new ResidentialHousingImport{PeriodId=2,TermCalendarId=269,PeriodName="Spring 2027",Assignments=http.Migrated&&!http.MarkerCreated?[new(10,31,100,200,"Savell Hall","101","Test")]:[],RecoveredCommuters=http.RecoveredCommuter&&!http.MarkerCreated?[new(10,31,200,"Commuter","101","Test")]:[]});
        var cache=new MemoryCache(new MemoryCacheOptions());cache.Set(ElementsHousingAuthentication.Key(config),"test");
        return new(config,cache,new HttpClient(http),migratedHousing:source,
            currentAssignmentExists:(student,period,_)=>Task.FromResult(http.Rows.Any(x=>x.Student==student&&x.Period==period)),
            allocations:(student,period,_)=>Task.FromResult(replicaLag?[]:http.Rows.Where(x=>x.Student==student&&x.Period==period).SelectMany(x=>Enumerable.Repeat(new Allocation(x.Room,21,Name(x.Room)),duplicate?2:1)).ToList()));
    }
    private static string Name(int room)=>room==31?"101":room==32?"102":"Old";
    private sealed record Resident(int Student,int Period,int Room);
    private sealed class Handler:HttpMessageHandler
    {
        internal List<Resident> Rows=[];internal List<string> Writes=[];internal bool Migrated,RecoveredCommuter,MarkerCreated,Fail;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var path=request.RequestUri!.AbsolutePath;object data;
            if(request.Method==HttpMethod.Post)
            {
                var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;var student=body["studentUIds"]![0]!.GetValue<int>();var period=body["housingPeriodId"]!.GetValue<int>();var room=body["housingPeriodRoomId"]!.GetValue<int>();var assign=path.EndsWith("/assign");
                Writes.Add($"{(assign?"assign":"deallocate")}:{student}:{period}:{room}");
                if(Fail)return new(HttpStatusCode.BadGateway){Content=new StringContent("{}")};
                if(assign){Rows.Add(new(student,period,room));MarkerCreated=true;}else Rows.RemoveAll(x=>x.Student==student&&x.Period==period&&x.Room==room);data=true;
            }
            else if(path.Contains("/get-assigned-rooms/"))
            {
                var student=int.Parse(path.Split('/').Last());data=Rows.Where(x=>x.Student==student).Select(x=>new{housingPeriodID=x.Period,housingPeriodPropertyID=21,building="Savell Hall",roomName=Name(x.Room)}).ToArray();
            }
            else data=new{housingPeriodID=2,housingPeriodPropertyID=21,propertyName="Savell Hall",rooms=new[]{new{housingPeriodRoomID=31,housingPeriodID=2,roomName="101",roomRate=100,perPersonRate=100},new{housingPeriodRoomID=32,housingPeriodID=2,roomName="102",roomRate=100,perPersonRate=100}}};
            return new(HttpStatusCode.OK){Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(new{isSuccess=true,data}),Encoding.UTF8,"application/json")};
        }
    }
}
