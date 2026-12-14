using System.Collections.Generic;
using CampusFlow.Housing;
using Xunit;

namespace CampusFlow.Domain.Tests.Housing;

public class HousingAuthoritativeRecoveryTests
{
    private static HousingWorkspaceRoom Room(int id,params int[] people)
    {
        var room=new HousingWorkspaceRoom { Id=id, Building="Residence", Name=id.ToString(), Capacity=10 };
        foreach(var person in people)room.Occupants.Add(new(){StudentUid=person,Name="Test student",Rate="Standard"});
        return room;
    }
    [Fact]
    public void Lost_removal_reply_is_reconciled_without_repeating_the_completed_removal()
    {
        var plan=HousingAuthoritativeRecovery.Review([Room(1,10,20)],[Room(1)],[Room(1,20)]);
        Assert.Equal(new[]{10,20},plan.Changed);Assert.Equal(new[]{20},plan.Removals);Assert.Empty(plan.Assignments);
    }
    [Fact]
    public void Completed_moves_are_preserved_but_still_receive_their_calculated_billing()
    {
        var plan=HousingAuthoritativeRecovery.Review([Room(1,10),Room(2)],[Room(1),Room(2,10)],[Room(1),Room(2,10)]);
        Assert.Equal(new[]{10},plan.Changed);Assert.Empty(plan.Removals);Assert.Empty(plan.Assignments);
    }
    [Fact]
    public void Remaining_moves_and_duplicate_live_rooms_are_replaced_only_for_changed_students()
    {
        var plan=HousingAuthoritativeRecovery.Review([Room(1,10,20),Room(2)],[Room(1,20),Room(2,10)],
            [Room(1,10,20,99),Room(2,10)]);
        Assert.Equal(new[]{10},plan.Removals);Assert.Equal(new[]{10},plan.Assignments);Assert.DoesNotContain(99,plan.Changed);
    }
    [Fact]
    public void A_pending_assignment_without_a_live_room_is_not_cleared_again()
    {
        var plan=HousingAuthoritativeRecovery.Review([Room(1,10),Room(2)],[Room(1),Room(2,10)],[Room(1),Room(2)]);
        Assert.Empty(plan.Removals);Assert.Equal(new[]{10},plan.Assignments);
    }
    [Fact]
    public void A_rate_only_change_does_not_remove_the_existing_room()
    {
        var before=Room(1,10);var desired=Room(1,10);desired.Occupants[0].Rate="Single";
        var plan=HousingAuthoritativeRecovery.Review([before],[desired],[Room(1,10)]);
        Assert.Equal(new[]{10},plan.Changed);Assert.Empty(plan.Removals);Assert.Empty(plan.Assignments);
    }
}
