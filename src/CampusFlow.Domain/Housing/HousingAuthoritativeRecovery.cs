using System.Collections.Generic;
using System.Linq;

namespace CampusFlow.Housing;

public static class HousingAuthoritativeRecovery
{
    // CampusFlow retains the desired plan. Read the current room to avoid replaying
    // a removal/assignment whose vendor reply was lost after the change committed.
    // Every originally changed student still receives the calculated billing replacement.
    public static HousingPartialRecoveryPlan Review(List<HousingWorkspaceRoom> before,
        List<HousingWorkspaceRoom> desired, List<HousingWorkspaceRoom> current)
    {
        var old = before.SelectMany(r => r.Occupants.Select(o => (Room:r.Id, Person:o)))
            .ToDictionary(x => x.Person.StudentUid);
        var target = desired.SelectMany(r => r.Occupants.Select(o => (Room:r.Id, Person:o)))
            .ToDictionary(x => x.Person.StudentUid);
        var live = current.SelectMany(r => r.Occupants.Select(o => (Room:r.Id, Person:o)))
            .GroupBy(x => x.Person.StudentUid).ToDictionary(x => x.Key,x => x.ToArray());
        var changed = old.Keys.Union(target.Keys).Where(id => !old.TryGetValue(id,out var a) ||
            !target.TryGetValue(id,out var b) || a.Room != b.Room || a.Person.Rate != b.Person.Rate ||
            a.Person.IntentionalSingle != b.Person.IntentionalSingle).Order().ToList();
        bool AtTarget(int id) => target.TryGetValue(id,out var wanted) && live.TryGetValue(id,out var rows) &&
            rows.Length == 1 && rows[0].Room == wanted.Room;
        var assignments = changed.Where(id => target.ContainsKey(id) && !AtTarget(id)).ToList();
        return new(changed, changed.Where(id => assignments.Contains(id) || live.ContainsKey(id) && !AtTarget(id)).ToList(), assignments);
    }
}
