using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace CampusFlow.Housing;

public class HousingAssignmentDraft : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public Guid? TenantId { get; private set; }
    public int PeriodId { get; private set; }
    public string BaselineJson { get; private set; } = "[]";
    public string RoomsJson { get; private set; } = "[]";
    public DateTime RefreshedAt { get; private set; }

    protected HousingAssignmentDraft() { }

    public HousingAssignmentDraft(Guid id, Guid tenantId, int periodId, string roomsJson, DateTime refreshedAt) : base(id)
    {
        TenantId = tenantId;
        PeriodId = periodId;
        Refresh(roomsJson, refreshedAt);
    }

    public void Save(string roomsJson) => RoomsJson = roomsJson;

    public void CommitStudent(int studentUid, int? roomId, HousingWorkspaceOccupant occupant, DateTime now)
    {
        if(studentUid<=0 || roomId is <=0 || occupant.StudentUid!=studentUid)throw new ArgumentException("Invalid student assignment.");
        List<HousingWorkspaceRoom> Merge(string json)
        {
            var rooms=JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(json)!;
            var target=roomId.HasValue ? rooms.SingleOrDefault(x=>x.Id==roomId)??throw new InvalidOperationException("The room is not in the saved housing catalog.") : null;
            foreach(var room in rooms)room.Occupants.RemoveAll(x=>x.StudentUid==studentUid);
            target?.Occupants.Add(JsonSerializer.Deserialize<HousingWorkspaceOccupant>(JsonSerializer.Serialize(occupant))!);
            return rooms;
        }
        var before=Merge(BaselineJson);var desired=Merge(RoomsJson);
        BaselineJson=JsonSerializer.Serialize(before);RoomsJson=JsonSerializer.Serialize(desired);
        var pending=HousingApplyProgress.Read(this);
        if(pending?.Status=="Needs review")
        {
            pending.BeforeJson=BaselineJson;pending.DesiredJson=RoomsJson;
            pending.Failures.RemoveAll(x=>x.StudentUid==studentUid);
            // An unrelated invalid pending row must not undo this verified individual send.
            var noPendingChanges=false;
            try { noPendingChanges=HousingWorkspacePlanner.Compare(before,desired,false).Count==0; }
            catch(ArgumentException) { }
            if(noPendingChanges)
            {pending.Status="Completed";pending.FinishedAt=now;pending.Failures.Clear();}
            pending.Save(this);
        }
    }
    public void Refresh(string roomsJson, DateTime refreshedAt)
    {
        BaselineJson = RoomsJson = roomsJson;
        RefreshedAt = refreshedAt;
    }
}
