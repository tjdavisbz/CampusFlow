using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;

namespace CampusFlow.StudentInformationSystems;

public sealed partial class ElementsHousingBillingWriter
{
    private async Task<List<BatchEntry>> ReadReplacementEntriesAsync(
        string token, int studentUid, int termId, int batchId, CancellationToken ct) =>
        SelectReplacementEntries(await GetEntriesAsync(token, studentUid, batchId, ct), studentUid, termId, batchId);

    internal static List<BatchEntry> SelectReplacementEntries(
        IReadOnlyList<BatchEntry> entries, int studentUid, int termId, int batchId)
    {
        // The batch is shared across students and terms. Only the selected student
        // and term are replaced; labels and import evidence do not establish scope.
        if (studentUid <= 0 || termId <= 0 || batchId <= 0 ||
            entries.Any(x => x.Id <= 0 || x.StudentUid != studentUid || x.BatchMasterId != batchId) ||
            entries.Select(x => x.Id).Distinct().Count() != entries.Count)
            throw new InvalidOperationException("Elements returned a housing charge outside the requested student or batch.");
        return entries.Where(x => x.TermCalendarId == termId).ToList();
    }

    internal static bool MatchesDesired(IReadOnlyList<BatchEntry> entries,
        IReadOnlyList<HousingChargeLine> desired, int termId, int studentUid) =>
        entries.Count == desired.Count && desired.Select((line, i) =>
            entries.Count(x => x.StudentUid == studentUid && x.TermCalendarId == termId &&
                x.Reference == Reference(termId, studentUid, i == 0 ? "BASE" : "SINGLE") &&
                x.TransactionDocumentId == line.TransactionDocumentId && x.Amount == line.Amount &&
                x.AccountsReceivableTypeId == line.AccountsReceivableTypeId && x.Description == line.Description) == 1).All(x => x);

    internal static HousingBillingReview BuildReview(int studentUid, int termId, IReadOnlyList<HousingChargeLine> desired,
        List<BatchEntry> entries, IReadOnlyList<BatchEntry>? generated = null)
    {
        var all = entries.Concat(generated ?? []).OrderBy(x => x.BatchMasterId).ThenBy(x => x.Id).ToArray();
        var identity = JsonSerializer.Serialize(new { Policy="authoritative-housing-batch-v1", studentUid,termId,
            Entries=all.Where(x=>x.Amount!=0),Desired=desired });
        return new(studentUid,termId,all.Sum(x=>x.Amount),desired.Sum(x=>x.Amount),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
    }
}
