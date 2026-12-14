using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CampusFlow.Housing;
using Xunit;
namespace CampusFlow.Domain.Tests.Housing;
public class HousingWorkProgressTests
{
    [Fact]public void Progress_tracks_verified_steps_distinctly_and_retains_failure_context()
    {
        var p=new HousingApplyProgress{PlannedWorkKeys=["remove:10","assign:10","bill:10"]};
        p.Record("Starting room removal for 10");p.Record("Room removal verified for 10");p.Record("Room removal verified for 10");
        p.Record("Starting room assignment for 10");p.Fail(new HousingRequestException("unavailable",503));
        Assert.Single(p.CompletedWorkKeys);var failure=Assert.Single(p.Failures);
        Assert.Equal(10,failure.StudentUid);Assert.Equal("Sending room assignment",failure.Stage);Assert.Equal("unavailable",failure.Code);
        p.Record("Room assignment verified for 10");Assert.Empty(p.Failures);
        p.Record("Existing billing preserved for 10; zero-charge commuter recovery");Assert.Equal(3,p.CompletedWorkKeys.Count);
    }
    private static HousingAssignmentDraft Draft()
    {
        var rooms=new List<HousingWorkspaceRoom>{new(){Id=1,Building="Commuter",Name="1",Capacity=10},new(){Id=2,Building="Commuter",Name="2",Capacity=10}};
        rooms[0].Occupants.Add(new(){StudentUid=10,Name="First",Notes="Original"});
        var draft=new HousingAssignmentDraft(Guid.NewGuid(),Guid.NewGuid(),1,JsonSerializer.Serialize(rooms),DateTime.UtcNow);
        rooms[0].Capacity=11;rooms[1].Occupants.Add(new(){StudentUid=20,Name="Other",Notes="Pending",IntentionalSingle=true});
        draft.Save(JsonSerializer.Serialize(rooms));
        new HousingApplyProgress{RunId=Guid.NewGuid(),Status="Needs review",BeforeJson=draft.BaselineJson,DesiredJson=draft.RoomsJson,
            Failures=[new(){StudentUid=10,WorkKey="bill:10"},new(){StudentUid=20,WorkKey="assign:20"}]}.Save(draft);
        return draft;
    }
    [Fact]public void One_student_commit_preserves_other_students_pending_changes_and_capacity()
    {
        var d=Draft();var run=HousingApplyProgress.Read(d)!.RunId;var refreshed=d.RefreshedAt;
        d.CommitStudent(10,2,new(){StudentUid=10,Name="First",Notes="Sent",Rate="Standard"},DateTime.UtcNow);
        var baseline=JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(d.BaselineJson)!;var desired=JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(d.RoomsJson)!;
        Assert.Equal(10,baseline[0].Capacity);Assert.Equal(11,desired[0].Capacity);Assert.DoesNotContain(baseline.SelectMany(x=>x.Occupants),x=>x.StudentUid==20);
        Assert.Equal("Pending",desired[1].Occupants.Single(x=>x.StudentUid==20).Notes);Assert.True(desired[1].Occupants.Single(x=>x.StudentUid==20).IntentionalSingle);
        Assert.Equal("Sent",baseline[1].Occupants.Single().Notes);Assert.Equal(refreshed,d.RefreshedAt);
        var p=HousingApplyProgress.Read(d)!;Assert.Equal(run,p.RunId);Assert.Equal("Needs review",p.Status);Assert.Equal(20,Assert.Single(p.Failures).StudentUid);
        Assert.Equal(d.BaselineJson,p.BeforeJson);Assert.Equal(d.RoomsJson,p.DesiredJson);
    }
    [Fact]public void Unresolved_single_sends_are_retained_beyond_the_success_history_limit()
    {
        var d=Draft();for(var id=1;id<=60;id++)HousingSingleSendHistory.Record(d,new(){StudentUid=id,Status="Failed",UpdatedAt=DateTime.UtcNow});
        for(var id=101;id<=160;id++)HousingSingleSendHistory.Record(d,new(){StudentUid=id,Status="Completed",UpdatedAt=DateTime.UtcNow});
        var history=HousingSingleSendHistory.Read(d);Assert.Equal(60,history.Count(x=>x.Status=="Failed"));Assert.Equal(50,history.Count(x=>x.Status=="Completed"));
        HousingSingleSendHistory.Record(d,new(){StudentUid=1,Status="Completed",UpdatedAt=DateTime.UtcNow});
        Assert.Single(HousingSingleSendHistory.Read(d),x=>x.StudentUid==1);Assert.Equal(59,HousingSingleSendHistory.Read(d).Count(x=>x.Status=="Failed"));
    }
}
