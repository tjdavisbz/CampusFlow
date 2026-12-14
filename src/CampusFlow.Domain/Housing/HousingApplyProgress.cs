using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Volo.Abp.Data;
namespace CampusFlow.Housing;

public class HousingApplyProgress
{
    public bool AuthoritativeAssignments { get; set; }
    public Guid RunId { get; set; }
    public string Status { get; set; } = "Running";
    public DateTime StartedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public Guid? UserId { get; set; }
    public string? RecoveryMode { get; set; }
    public Guid? RecoveryOfRunId { get; set; }
    public string? ReviewReason { get; set; }
    public string? FailureCode { get; set; }
    public int? FailureHttpStatus { get; set; }
    public string BeforeJson { get; set; } = "[]";
    public string DesiredJson { get; set; } = "[]";
    public List<string> Operations { get; set; } = [];
    public List<string> PlannedWorkKeys { get; set; } = [];
    public List<string> CompletedWorkKeys { get; set; } = [];
    public List<HousingWorkFailure> Failures { get; set; } = [];
    public string? CurrentWorkKey { get; set; }
    public string? CurrentStage { get; set; }
    public int? StudentUid { get; set; }
    public string? StudentName { get; set; }
    public const string SingleKey = "HousingSingleSendV1";
    public void Record(string operation)
    {
        Operations.Add(operation);
        var stages = new[] { ("current room check", "remove", "Checking existing room"), ("room removal", "remove", "Removing previous room"), ("room assignment", "assign", "Sending room assignment"),
            ("charge reconciliation", "bill", "Sending housing charges") };
        foreach (var (match,key,label) in stages)
        {
            var prefix = "Starting " + match + " for ";
            if (operation.StartsWith(prefix,StringComparison.Ordinal))
            { CurrentWorkKey=key+":"+operation[prefix.Length..];CurrentStage=label; }
        }
        if(operation.StartsWith("Starting capacity ",StringComparison.Ordinal))
        { CurrentWorkKey=operation.EndsWith("increases",StringComparison.Ordinal)?"capacity:increase":"capacity:decrease";CurrentStage="Updating room capacities"; }
        var verified = new[] { ("Room removal verified for ","remove"), ("Room assignment verified for ","assign"), ("Charges verified for ","bill") };
        foreach(var (prefix,key) in verified)
            if(operation.StartsWith(prefix,StringComparison.Ordinal)) Complete(key+":"+operation[prefix.Length..]);
        const string retained="Existing room retained for ", absent="Previous room already absent for ";
        if(operation.StartsWith(retained,StringComparison.Ordinal))
        {var id=operation[retained.Length..];Complete("remove:"+id);Complete("assign:"+id);}
        if(operation.StartsWith(absent,StringComparison.Ordinal))Complete("remove:"+operation[absent.Length..]);
        const string preserved="Existing billing preserved for ";
        if(operation.StartsWith(preserved,StringComparison.Ordinal))Complete("bill:"+operation[preserved.Length..].Split(';')[0]);
        if(operation=="Capacity increases verified")Complete("capacity:increase");
        if(operation=="Capacity decreases verified")Complete("capacity:decrease");
    }
    public void Complete(string key)
    { if(!CompletedWorkKeys.Contains(key))CompletedWorkKeys.Add(key);Failures.RemoveAll(x=>x.WorkKey==key); }
    public void Fail(Exception error)
    {
        FailureCode=HousingApplyFailure.Code(error);FailureHttpStatus=(error as HousingRequestException)?.StatusCode;
        var key=CurrentWorkKey??"preparation";
        int? uid=key.StartsWith("capacity:",StringComparison.Ordinal)?null:int.TryParse(key.Split(':').Last(),out var parsed)?parsed:null;
        Failures.RemoveAll(x=>x.WorkKey==key);
        Failures.Add(new(){WorkKey=key,Stage=CurrentStage??"Preparing housing changes",StudentUid=uid,Code=FailureCode,Message=HousingApplyFailure.Description(FailureCode)});
    }
    public bool IsInterrupted(DateTime now) => Status == "Running" && now - (UpdatedAt ?? StartedAt) >= TimeSpan.FromMinutes(30);
    public bool CanRecover(DateTime now) => Status == "Needs review" && FinishedAt is not null || IsInterrupted(now);
    public static HousingApplyProgress? Read(HousingAssignmentDraft draft, string key = "HousingApplyV1") =>
        draft.ExtraProperties.TryGetValue(key,out var value) && value is not null
            ? JsonSerializer.Deserialize<HousingApplyProgress>(value.ToString()!) : null;
    public void Save(HousingAssignmentDraft draft, string key = "HousingApplyV1")=>draft.SetProperty(key,JsonSerializer.Serialize(this));
    public static void Archive(HousingAssignmentDraft draft, HousingApplyProgress progress)
    {
        var history = draft.ExtraProperties.TryGetValue("HousingApplyHistoryV1", out var value) && value is not null
            ? JsonSerializer.Deserialize<List<HousingApplyProgress>>(value.ToString()!)! : [];
        if (history.Count >= 20) throw new InvalidOperationException("Housing recovery history needs administrator review before another attempt.");
        history.Add(progress);
        draft.SetProperty("HousingApplyHistoryV1", JsonSerializer.Serialize(history));
    }
    public static void EnsureEditable(HousingAssignmentDraft draft,DateTime now,bool refreshing=false)
    {
        var p=Read(draft);if(p is null||p.Status is "Completed" or "Reviewed")return;
        if (refreshing && (p.Status == "Needs review" || p.IsInterrupted(now)))
            throw new InvalidOperationException("This partial apply still has a saved plan. Review recovery to retain its assignments; Refresh cannot discard it.");
        if(!refreshing || (p.Status=="Running" && now-(p.UpdatedAt??p.StartedAt)<TimeSpan.FromMinutes(30)))
            throw new InvalidOperationException("A housing apply is running or needs review. Check live assignments and charges, then refresh after the operation has stopped before preparing another apply.");
    }
}
