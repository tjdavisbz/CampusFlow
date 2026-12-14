using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using NSubstitute;
using Xunit;
namespace CampusFlow.Application.Tests.Housing;
public partial class HousingApplyTests
{
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Already_correct_live_rooms_are_not_removed_or_reassigned_even_if_SQL_is_behind(bool sqlMatches)
    {
        Desired(r=>r[1].Occupants.Add(new(){StudentUid=10,Rate="Standard"}));_writer.Assigned[10]=("Commuter","000");
        if(sqlMatches)_reader.GetRoomsAsync(1,Arg.Any<CancellationToken>()).Returns(JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(_draft.RoomsJson)!);
        var result=await _service.ApplyAssignmentsAsync(Input(false));
        Assert.Equal("Completed",result.ApplyStatus);Assert.Empty(_writer.Calls);Assert.Empty(_writer.ClearedStudents);Assert.Equal(100,result.ProgressPercent);
        await _reader.Received(1).GetRoomsAsync(1,Arg.Any<CancellationToken>());
        await _billing.Received(1).ReconcileAsync(10,268,Arg.Any<IReadOnlyList<HousingChargeLine>>(),Arg.Any<IReadOnlyCollection<int>>(),Arg.Any<CancellationToken>());
    }
    [Fact]public async Task A_SQL_match_does_not_conceal_a_different_live_room()
    {
        Desired(r=>r[1].Occupants.Add(new(){StudentUid=10,Rate="Standard"}));
        _reader.GetRoomsAsync(1,Arg.Any<CancellationToken>()).Returns(JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(_draft.RoomsJson)!);
        _writer.Assigned[10]=("Commuter","001");
        await _service.ApplyAssignmentsAsync(Input(false));
        Assert.Equal(new[]{10},_writer.ClearedStudents);Assert.Equal(("Commuter","000"),_writer.Assigned[10]);Assert.Equal(new[]{"remove","assign"},_writer.Calls);
    }
    [Fact]public async Task Only_the_student_with_a_real_room_delta_is_written()
    {
        Desired(r=>r[1].Occupants.AddRange([new(){StudentUid=10},new(){StudentUid=11}]));_writer.Assigned[10]=("Commuter","000");
        await _service.ApplyAssignmentsAsync(Input(false));Assert.Equal(new[]{"assign"},_writer.Calls);Assert.Empty(_writer.ClearedStudents);
        Assert.Equal(("Commuter","000"),_writer.Assigned[11]);
    }
}
