using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using NSubstitute;
using Volo.Abp;
using Xunit;
namespace CampusFlow.Application.Tests.Housing;
public partial class HousingApplyTests
{
    [Fact]public async Task Unrelated_Elements_changes_do_not_block_an_assignment()
    {
        Desired(r=>r[1].Occupants.Add(new(){StudentUid=10,Rate="Standard"}));
        var live=JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(_draft.BaselineJson)!;
        live[0].Occupants.Add(new(){StudentUid=999,Rate="Standard"});
        _reader.GetRoomsAsync(1,Arg.Any<CancellationToken>()).Returns(live);
        _writer.Assigned[999]=("Bridges Hall","101");
        await _service.ApplyAssignmentsAsync(Input(false));
        Assert.Equal(("Commuter","000"),_writer.Assigned[10]);
        Assert.Equal(("Bridges Hall","101"),_writer.Assigned[999]);
        Assert.DoesNotContain(999,_writer.ClearedStudents);
    }
    [Fact]public async Task A_different_existing_room_is_cleared_before_the_CampusFlow_target_is_assigned()
    {
        _before[0].Occupants.Add(new(){StudentUid=10,Rate="Standard"});
        _draft.Refresh(JsonSerializer.Serialize(_before),DateTime.UtcNow);
        Desired(r=>{r[1].Occupants.Add(r[0].Occupants.Single());r[0].Occupants.Clear();});
        _writer.Assigned[10]=("Commuter","001");
        await _service.ApplyAssignmentsAsync(Input(false));
        Assert.Equal(new[]{"remove","assign"},_writer.Calls);
        Assert.Equal(("Commuter","000"),_writer.Assigned[10]);
    }
    [Fact]public async Task Actual_destination_capacity_remains_a_business_rule()
    {
        Desired(r=>r[0].Occupants.Add(new(){StudentUid=10,Rate="Standard"}));
        var live=JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(_draft.BaselineJson)!;
        live[0].Occupants.AddRange([new(){StudentUid=98,Rate="Standard"},new(){StudentUid=99,Rate="Standard"}]);
        _reader.GetRoomsAsync(1,Arg.Any<CancellationToken>()).Returns(live);
        var error=await Assert.ThrowsAsync<UserFriendlyException>(()=>_service.ApplyAssignmentsAsync(Input()));
        Assert.Contains("capacity",error.Message);Assert.Empty(_writer.ClearedStudents);Assert.Empty(_writer.Calls);
    }
    [Fact]public async Task One_student_cannot_be_saved_in_two_destination_rooms()
    {
        Desired(r=>{r[1].Occupants.Add(new(){StudentUid=10,Rate="Standard"});r[2].Occupants.Add(new(){StudentUid=10,Rate="Standard"});});
        await Assert.ThrowsAsync<UserFriendlyException>(()=>_service.ApplyAssignmentsAsync(Input(false)));
        Assert.Empty(_writer.ClearedStudents);
    }
    [Fact]public async Task A_rate_only_change_also_restores_the_CampusFlow_room()
    {
        _before[0].Occupants.Add(new(){StudentUid=10,Rate="Standard"});
        _draft.Refresh(JsonSerializer.Serialize(_before),DateTime.UtcNow);
        Desired(r=>r[0].Occupants[0].IntentionalSingle=true);
        _writer.Assigned[10]=("Commuter","001");
        await _service.ApplyAssignmentsAsync(Input());
        Assert.Equal(("Bridges Hall","101"),_writer.Assigned[10]);Assert.Contains(10,_writer.ClearedStudents);
    }
    [Fact]public async Task Interrupted_new_runs_resume_the_saved_targets_even_when_Elements_has_another_room()
    {
        Desired(r=>{r[1].Occupants.Add(new(){StudentUid=10,Name="First",Rate="Standard"});r[2].Occupants.Add(new(){StudentUid=11,Name="Second",Rate="Standard"});});
        _writer.FailAtStudent=11;
        await Assert.ThrowsAsync<UserFriendlyException>(()=>_service.ApplyAssignmentsAsync(Input(false)));
        Assert.True(HousingApplyProgress.Read(_draft)!.AuthoritativeAssignments);
        var desired=_draft.RoomsJson;
        _writer.FailAtStudent=null;_writer.Assigned[10]=("Bridges Hall","101");
        _billing.ReviewAsync(Arg.Any<int>(),268,Arg.Any<IReadOnlyList<HousingChargeLine>>(),Arg.Any<IReadOnlyCollection<int>>(),Arg.Any<CancellationToken>())
            .Returns(c=>new HousingBillingReview(c.ArgAt<int>(0),268,123,0,"old-external-charge"));
        var review=await _service.PreviewRecoveryAsync(1);Assert.Equal("partial",review.Mode);
        // Existing Elements charges can change while this authoritative plan remains unchanged.
        _billing.ReviewAsync(Arg.Any<int>(),268,Arg.Any<IReadOnlyList<HousingChargeLine>>(),Arg.Any<IReadOnlyCollection<int>>(),Arg.Any<CancellationToken>())
            .Returns(c=>new HousingBillingReview(c.ArgAt<int>(0),268,999,0,"different-external-charge"));
        var result=await _service.ResumePartialAssignmentsAsync(Recover(review));
        Assert.Equal("Completed",result.ApplyStatus);Assert.Equal(desired,_draft.BaselineJson);
        Assert.Equal(("Commuter","000"),_writer.Assigned[10]);Assert.Equal(("Commuter","001"),_writer.Assigned[11]);
        await _billing.DidNotReceiveWithAnyArgs().ReconcileReviewedAsync(default,default,default!,default!,default!,default);
    }
}
