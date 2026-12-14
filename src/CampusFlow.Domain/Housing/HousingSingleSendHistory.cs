using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp.Data;

namespace CampusFlow.Housing;

public static class HousingSingleSendHistory
{
    private const string Key="HousingStudentSendsV1";
    public static List<HousingStudentSendResult> Read(HousingAssignmentDraft draft) =>
        draft.ExtraProperties.TryGetValue(Key,out var value)&&value is not null
            ? JsonSerializer.Deserialize<List<HousingStudentSendResult>>(value.ToString()!)??[] : [];
    public static void Record(HousingAssignmentDraft draft,HousingStudentSendResult result)
    {
        var rows=Read(draft);rows.RemoveAll(x=>x.StudentUid==result.StudentUid);rows.Add(result);
        // Unresolved sends remain visible until the student is successfully sent.
        var retained=rows.Where(x=>x.Status!="Completed").Concat(rows.Where(x=>x.Status=="Completed").OrderByDescending(x=>x.UpdatedAt).Take(50)).ToList();
        draft.SetProperty(Key,JsonSerializer.Serialize(retained));
    }
}
