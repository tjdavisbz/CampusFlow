using System;
using System.Collections.Generic;
using System.Linq;
using CampusFlow.Housing;
using Xunit;

namespace CampusFlow.Domain.Tests.Housing;

public class CommuterCatalogRecoveryTests
{
    [Fact] public void Rebuilt_commuter_rooms_keep_the_roster_and_supersede_stale_legacy_residential_placement()
    {
        var source = Source();
        source.Assignments.Add(new(10,30,100,200,"Savell Hall","101","Student"));
        var rooms = Rooms();
        source.MergeInto(2, rooms);
        Assert.Equal(10, Assert.Single(rooms[0].Occupants).StudentUid);
        Assert.Empty(rooms[2].Occupants);
        source.MergeInto(2, rooms);
        Assert.Single(rooms.SelectMany(x => x.Occupants));
    }

    [Fact] public void A_new_live_assignment_takes_precedence_over_the_pre_rebuild_room()
    {
        var source=Source(); var rooms=Rooms();
        rooms[1].Occupants.Add(new() { StudentUid=10,Name="Student",Notes="New assignment" });
        source.MergeInto(2,rooms);
        Assert.Empty(rooms[0].Occupants);
        Assert.Equal("New assignment",Assert.Single(rooms[1].Occupants).Notes);
    }

    [Fact] public void Recovery_preserves_unrelated_residents_and_does_not_change_room_capacity()
    {
        var source=Source();var rooms=Rooms();var resident=new HousingWorkspaceOccupant { StudentUid=20,Name="Resident",Rate="Savell Triple Occupancy",IntentionalSingle=true,Notes="Keep" };
        rooms[2].Occupants.Add(resident);source.MergeInto(2,rooms);
        Assert.Same(resident,Assert.Single(rooms[2].Occupants));Assert.Equal(10,rooms[0].Capacity);
    }

    [Fact] public void A_missing_or_ambiguous_replacement_room_does_not_partially_replace_the_roster()
    {
        var source=Source();source.RecoveredCommuters.Add(new(11,99,551,"Commuter","Missing","Other"));
        var rooms=Rooms();Assert.Throws<InvalidOperationException>(()=>source.MergeInto(2,rooms));Assert.All(rooms,x=>Assert.Empty(x.Occupants));
    }

    [Fact] public void Recovery_cannot_be_used_for_another_period_or_for_a_residential_room()
    {
        Assert.Throws<InvalidOperationException>(()=>Source().MergeInto(3,Rooms()));
        var source=Source();source.RecoveredCommuters=[new(10,30,200,"Savell Hall","101","Student")];
        Assert.Throws<InvalidOperationException>(()=>source.MergeInto(2,Rooms()));
    }

    private static ResidentialHousingImport Source()=>new() { PeriodId=2,TermCalendarId=269,PeriodName="Spring 2027",
        RecoveredCommuters=[new(10,31,550,"Commuter","1","Student")] };
    private static List<HousingWorkspaceRoom> Rooms()=>[
        new(){Id=31,Building="Commuter",Name="1",Capacity=10},new(){Id=32,Building="Commuter",Name="30",Capacity=10},
        new(){Id=30,Building="Savell Hall",Name="101",Capacity=2}];
}
