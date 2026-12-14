using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;

namespace CampusFlow.Housing;

public partial class HousingWorkspaceAppService
{
    private async Task ValidateTargetRoomLimitsAsync(int periodId, List<HousingWorkspaceRoom> desired,
        IReadOnlyCollection<int> changedIds, IReadOnlyList<HousingCapacityChange> capacityChanges, List<HousingWorkspaceRoom>? snapshot=null)
    {
        var destinations = desired.Where(r => r.Occupants.Any(o => changedIds.Contains(o.StudentUid)) ||
            capacityChanges.Any(x => x.RoomId == r.Id)).ToList();
        // Removing housing needs no catalog/roommate comparison. Existing rooms are
        // resolved and cleared per student by the assignment writer.
        if (destinations.Count == 0) return;
        var live = snapshot ?? await _elements.GetRoomsAsync(periodId);
        foreach (var target in destinations)
        {
            var actual = live.SingleOrDefault(r => r.Id == target.Id)
                ?? throw new UserFriendlyException($"{target.Building} / {target.Name} is no longer available in Elements.");
            var limit = capacityChanges.Any(x => x.RoomId == target.Id) ? target.Capacity : actual.Capacity;
            var students = actual.Occupants.Where(o => !changedIds.Contains(o.StudentUid)).Select(o => o.StudentUid)
                .Union(target.Occupants.Where(o => changedIds.Contains(o.StudentUid)).Select(o => o.StudentUid)).Count();
            if (students > limit)
                throw new UserFriendlyException($"{target.Building} / {target.Name} would have {students} students but capacity is {limit}. Adjust the assignments or capacity before applying.");
        }
    }
}
