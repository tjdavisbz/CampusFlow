using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using CampusFlow.StudentInformationSystems;
using NSubstitute;
using Volo.Abp;
using Volo.Abp.Users;
using Xunit;
namespace CampusFlow.Application.Tests.Housing;
public partial class HousingApplyTests
{
    private ApplyHousingDraftInput SingleInput()=>new(){PeriodId=1,Revision=_draft.ConcurrencyStamp,StudentUid=10,RoomId=1,Rate="Standard",IntentionalSingle=true,Notes="Selected row",Confirmed=true};
    private void SingleStudent()=>_students.FindByExternalStudentIdAsync("10",Arg.Any<CancellationToken>()).Returns(
        new StudentInformationSystemStudent(StudentInformationSystemProvider.ThesisElements,"10","test","student@example.test","Test",null,"Student"));
    private IDisposable SingleDispatch()
    {
        var dispatch=new HousingRecoveryDispatch{Id=Guid.NewGuid(),Mode="single",UserId=_service.LazyServiceProvider.LazyGetRequiredService<ICurrentUser>().Id!.Value,StartedAt=new(2026,11,5,12,0,0,DateTimeKind.Utc)};
        dispatch.Save(_draft);return HousingRecoveryDispatch.EnterExecution(dispatch.Id);
    }
    [Fact]public async Task Independent_send_writes_only_one_student_and_preserves_the_other_pending_plan()
    {
        SingleStudent();Desired(r=>r[2].Occupants.Add(new(){StudentUid=20,Name="Other",Notes="Keep me"}));
        new HousingApplyProgress{Status="Needs review",RunId=Guid.NewGuid(),BeforeJson=_draft.BaselineJson,DesiredJson=_draft.RoomsJson,FinishedAt=DateTime.UtcNow}.Save(_draft);
        var input=SingleInput();input.SingleReviewVersion=(await _service.PreviewStudentAsync(input)).ReviewVersion;
        using(SingleDispatch())await _service.ApplyAssignmentsAsync(input);
        Assert.Empty(_writer.ClearedStudents);Assert.Equal(("Bridges Hall","101"),_writer.Assigned[10]);Assert.False(_writer.Assigned.ContainsKey(20));
        await _billing.Received(1).ReconcileAsync(10,268,Arg.Is<System.Collections.Generic.IReadOnlyList<HousingChargeLine>>(x=>x.Sum(y=>y.Amount)==4625),Arg.Any<System.Collections.Generic.IReadOnlyCollection<int>>(),Arg.Any<CancellationToken>());
        var desired=JsonSerializer.Deserialize<System.Collections.Generic.List<HousingWorkspaceRoom>>(_draft.RoomsJson)!;
        Assert.Equal("Keep me",desired[2].Occupants.Single().Notes);Assert.Single(JsonSerializer.Deserialize<System.Collections.Generic.List<HousingWorkspaceRoom>>(_draft.BaselineJson)!.SelectMany(x=>x.Occupants));
        Assert.Equal("Needs review",HousingApplyProgress.Read(_draft)!.Status);Assert.Equal("Completed",HousingApplyProgress.Read(_draft,HousingApplyProgress.SingleKey)!.Status);
        var status=await _service.GetProgressAsync(1);Assert.Empty(status!.Rooms);Assert.Empty(status.BaselineRooms);Assert.Equal(100,status.ProgressPercent);
    }
    [Theory][InlineData("fees")][InlineData("confirmation")][InlineData("dispatch")][InlineData("full")][InlineData("student")]
    public async Task Individual_send_requires_a_current_review_and_real_queued_execution(string invalid)
    {
        SingleStudent();var input=SingleInput();input.SingleReviewVersion=(await _service.PreviewStudentAsync(input)).ReviewVersion;
        if(invalid=="fees")input.IntentionalSingle=false;
        if(invalid=="confirmation")input.Confirmed=false;
        if(invalid=="full")_before[0].Occupants.AddRange([new(){StudentUid=20},new(){StudentUid=30}]);
        if(invalid=="student")_students.FindByExternalStudentIdAsync("10",Arg.Any<CancellationToken>()).Returns((StudentInformationSystemStudent?)null);
        using var execution=invalid=="dispatch"?null:SingleDispatch();
        await Assert.ThrowsAsync<UserFriendlyException>(()=>_service.ApplyAssignmentsAsync(input));Assert.Empty(_writer.Calls);Assert.Empty(_writer.ClearedStudents);Assert.Empty(_billing.ReceivedCalls());
    }
    [Fact]public async Task Retrying_an_already_correct_individual_room_does_not_clear_or_reassign_it()
    {
        SingleStudent();_writer.Assigned[10]=("Bridges Hall","101");var input=SingleInput();input.SingleReviewVersion=(await _service.PreviewStudentAsync(input)).ReviewVersion;
        using(SingleDispatch())await _service.ApplyAssignmentsAsync(input);
        Assert.Empty(_writer.Calls);Assert.Empty(_writer.ClearedStudents);Assert.Single(_billing.ReceivedCalls().Where(x=>x.GetMethodInfo().Name=="ReconcileAsync"));
    }
    [Fact]public async Task Unconfirmed_individual_assignment_retains_plan_and_does_not_post_charges()
    {
        SingleStudent();Desired(r=>r[2].Occupants.Add(new(){StudentUid=20}));var original=_draft.RoomsJson;_writer.SuppressAssignment=true;
        var input=SingleInput();input.SingleReviewVersion=(await _service.PreviewStudentAsync(input)).ReviewVersion;
        using(SingleDispatch())await Assert.ThrowsAsync<UserFriendlyException>(()=>_service.ApplyAssignmentsAsync(input));
        Assert.Equal(original,_draft.RoomsJson);Assert.Empty(_billing.ReceivedCalls());var p=HousingApplyProgress.Read(_draft,HousingApplyProgress.SingleKey)!;
        Assert.Equal("Needs review",p.Status);Assert.Equal(10,Assert.Single(p.Failures).StudentUid);Assert.Equal("Test Student",p.StudentName);
    }
    [Fact]public async Task Independent_removal_clears_only_that_students_room_and_charges_and_preserves_other_edits()
    {
        SingleStudent();_before[0].Occupants.Add(new(){StudentUid=10,Name="Test Student",Rate="Standard"});
        _draft.Refresh(JsonSerializer.Serialize(_before),DateTime.UtcNow);
        Desired(rooms=>{rooms[0].Occupants.Clear();rooms[2].Occupants.Add(new(){StudentUid=20,Notes="Keep pending"});});
        _writer.Assigned[10]=("Bridges Hall","101");_writer.Assigned[20]=("Commuter","000");
        var input=SingleInput();input.RoomId=null;input.RemoveAssignment=true;
        input.SingleReviewVersion=(await _service.PreviewStudentAsync(input)).ReviewVersion;
        using(SingleDispatch())await _service.ApplyAssignmentsAsync(input);
        Assert.Equal(new[]{10},_writer.ClearedStudents);Assert.False(_writer.Assigned.ContainsKey(10));Assert.Equal(("Commuter","000"),_writer.Assigned[20]);
        await _billing.Received(1).ReconcileAsync(10,268,Arg.Is<System.Collections.Generic.IReadOnlyList<HousingChargeLine>>(x=>x.Count==0),Arg.Any<System.Collections.Generic.IReadOnlyCollection<int>>(),Arg.Any<CancellationToken>());
        Assert.DoesNotContain(JsonSerializer.Deserialize<System.Collections.Generic.List<HousingWorkspaceRoom>>(_draft.BaselineJson)!.SelectMany(x=>x.Occupants),x=>x.StudentUid==10);
        Assert.Equal("Keep pending",JsonSerializer.Deserialize<System.Collections.Generic.List<HousingWorkspaceRoom>>(_draft.RoomsJson)![2].Occupants.Single().Notes);
    }
    [Fact]public async Task Repeating_an_already_absent_students_removal_does_not_send_another_room_write()
    {
        SingleStudent();var input=SingleInput();input.RoomId=null;input.RemoveAssignment=true;
        input.SingleReviewVersion=(await _service.PreviewStudentAsync(input)).ReviewVersion;
        using(SingleDispatch())await _service.ApplyAssignmentsAsync(input);
        Assert.Empty(_writer.Calls);Assert.Empty(_writer.ClearedStudents);
        Assert.Equal(100,(await _service.GetProgressAsync(1))!.ProgressPercent);
        await _billing.Received(1).ReconcileAsync(10,268,Arg.Is<System.Collections.Generic.IReadOnlyList<HousingChargeLine>>(x=>x.Count==0),Arg.Any<System.Collections.Generic.IReadOnlyCollection<int>>(),Arg.Any<CancellationToken>());
    }
    [Fact]public async Task A_removal_review_cannot_be_reused_to_assign_a_room()
    {
        SingleStudent();var input=SingleInput();input.RoomId=null;input.RemoveAssignment=true;
        input.SingleReviewVersion=(await _service.PreviewStudentAsync(input)).ReviewVersion;
        input.RemoveAssignment=false;input.RoomId=1;
        using(SingleDispatch())await Assert.ThrowsAsync<UserFriendlyException>(()=>_service.ApplyAssignmentsAsync(input));
        Assert.Empty(_writer.Calls);Assert.Empty(_billing.ReceivedCalls());
    }
    [Fact]public async Task A_failed_student_is_recorded_while_other_students_finish_and_billing_skips_the_failed_room()
    {
        Desired(r=>r[1].Occupants.AddRange([new(){StudentUid=10},new(){StudentUid=11},new(){StudentUid=12}]));_writer.FailAtStudent=11;
        var result=await _service.ApplyAssignmentsAsync(Input(false));
        Assert.Equal("Needs review",result.ApplyStatus);Assert.Equal(11,Assert.Single(result.FailedWork).StudentUid);Assert.True(_writer.Assigned.ContainsKey(10));Assert.True(_writer.Assigned.ContainsKey(12));
        await _billing.DidNotReceive().ReconcileAsync(11,Arg.Any<int>(),Arg.Any<System.Collections.Generic.IReadOnlyList<HousingChargeLine>>(),Arg.Any<System.Collections.Generic.IReadOnlyCollection<int>>(),Arg.Any<CancellationToken>());
        Assert.Equal(2,_billing.ReceivedCalls().Count(x=>x.GetMethodInfo().Name=="ReconcileAsync"));Assert.InRange(result.ProgressPercent,1,99);
    }
}
