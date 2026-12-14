using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using CampusFlow.Permissions;
using CampusFlow.StudentInformationSystems;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace CampusFlow.Housing;

[Authorize(CampusFlowPermissions.Admin.HousingAssignments)]
public partial class HousingWorkspaceAppService : CampusFlowAppService, IHousingWorkspaceAppService
{
    private readonly IRepository<HousingAssignmentDraft, Guid> _drafts;
    private readonly IRepository<HousingRateSchedule, Guid> _rateSchedules;
    private readonly IElementsHousingReader _elements;
    private readonly IElementsHousingAssignmentWriter _writer;
    private readonly IElementsHousingBillingWriter _billingWriter;
    private readonly IConfiguration _configuration;
    private readonly IStudentInformationSystemStudentLookup _students;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    public HousingWorkspaceAppService(IRepository<HousingAssignmentDraft, Guid> drafts,
        IRepository<HousingRateSchedule, Guid> rateSchedules, IElementsHousingReader elements,
        IElementsHousingAssignmentWriter writer, IElementsHousingBillingWriter billingWriter,
        IConfiguration configuration, IUnitOfWorkManager unitOfWorkManager,
        IEnumerable<IStudentInformationSystemStudentLookup> students)
    {
        _drafts = drafts; _rateSchedules = rateSchedules; _elements = elements; _writer = writer; _billingWriter = billingWriter;
        _configuration = configuration;
        _unitOfWorkManager = unitOfWorkManager;
        _students = students.Single(x => x.Provider == StudentInformationSystemProvider.ThesisElements);
    }
    public async Task<HousingPeriodSetup> GetPeriodSetupAsync(int periodId)
    {
        Tenant();
        if (periodId <= 0) throw new UserFriendlyException("Choose a housing period.");
        try { return await _elements.GetPeriodSetupAsync(periodId); }
        catch (InvalidOperationException exception) { throw new UserFriendlyException(exception.Message); }
    }
    private Guid Tenant() => CurrentTenant.Id ?? throw new UserFriendlyException("Select a university before managing housing.");
    private async Task<HousingAssignmentDraft?> Find(int periodId)
    {
        var tenant = Tenant();
        return await _drafts.FindAsync(x => x.TenantId == tenant && x.PeriodId == periodId);
    }
    private async Task<(List<HousingRateAmount> Rates, string Revision)> SavedRatesAsync(int periodId, int termCalendarId)
    {
        var tenant = Tenant();
        var schedule = await _rateSchedules.FindAsync(x => x.TenantId == tenant && x.PeriodId == periodId);
        if (schedule is null || schedule.TermCalendarId != termCalendarId)
            throw new UserFriendlyException("Save the housing fee amounts in Admin → Housing → Fee Setup before applying charges.");
        var rates = JsonSerializer.Deserialize<List<HousingRateAmount>>(schedule.RatesJson)
            ?? throw new UserFriendlyException("The saved housing fee amounts could not be read.");
        return (rates, schedule.ConcurrencyStamp);
    }
    public async Task<string> GetRateRevisionAsync(int periodId)
    {
        var draft=await Find(periodId)??throw new UserFriendlyException("Refresh from Elements first.");
        if(!NeedsResidentialRates(Read(draft.BaselineJson),Read(draft.RoomsJson)))return "";
        var pricing = await _elements.GetPricingAsync(periodId);
        return (await SavedRatesAsync(periodId, pricing.TermCalendarId)).Revision;
    }
    public async Task<List<HousingPeriodOption>> GetPeriodsAsync() { Tenant(); return await _elements.GetPeriodsAsync(); }
    public async Task<HousingWorkspaceState?> GetAsync(int periodId)
    {
        var draft = await Find(periodId);
        return draft is null ? null : Map(draft);
    }
    public async Task<HousingWorkspaceState> RefreshAsync(int periodId, string? revision)
    {
        var tenant = Tenant();
        if (!(await _elements.GetPeriodsAsync()).Any(x => x.Id == periodId))
            throw new UserFriendlyException("Choose an available housing period.");
        var draft = await Find(periodId);
        if (draft is not null) { EnsureEditable(draft,refreshing:true);CheckRevision(draft, revision); }
        else if (!string.IsNullOrEmpty(revision)) throw new UserFriendlyException("This draft no longer exists. Reload the page.");
        var rooms = await _elements.GetRoomsAsync(periodId);
        // Elements may already contain over-capacity rooms. Import the real snapshot so
        // staff can see and resolve them; only Apply enforces capacity compliance.
        Validate(rooms, rooms, requireCapacityCompliance: false);
        if (draft is not null)
        {
            // Rate choices and intentional-single flags are CampusFlow billing metadata,
            // not Elements room fields. Preserve only values from the last successful
            // Apply; discard any newer, unapplied draft edits during Refresh.
            var applied = Read(draft.BaselineJson)
                .SelectMany(room => room.Occupants.Select(occupant => (room.Id, occupant)))
                .ToDictionary(x => (x.Id, x.occupant.StudentUid));
            foreach (var room in rooms)
                foreach (var occupant in room.Occupants)
                    if (applied.TryGetValue((room.Id, occupant.StudentUid), out var previous))
                    {
                        occupant.Rate = previous.occupant.Rate;
                        occupant.IntentionalSingle = previous.occupant.IntentionalSingle;
                        occupant.Notes = previous.occupant.Notes;
                    }
        }
        var json = JsonSerializer.Serialize(rooms);
        if (draft is null)
        {
            draft = new HousingAssignmentDraft(GuidGenerator.Create(), tenant, periodId, json, Clock.Now);
            await _drafts.InsertAsync(draft, autoSave: true);
        }
        else { draft.Refresh(json, Clock.Now);var progress=HousingApplyProgress.Read(draft);if(progress is not null){if(progress.Status!="Completed"){progress.Status="Reviewed";progress.FinishedAt=Clock.Now;}progress.Save(draft);}await _drafts.UpdateAsync(draft, autoSave: true); }
        return Map(draft);
    }
    public async Task<HousingWorkspaceState> SaveAsync(HousingWorkspaceState input)
    {
        var draft = await Find(input.PeriodId) ?? throw new UserFriendlyException("Refresh from Elements first.");
        EnsureEditable(draft);
        if (draft.Id != input.Id) throw new UserFriendlyException("Reload the current draft.");
        CheckRevision(draft, input.Revision);
        var baseline = Read(draft.BaselineJson);
        Validate(baseline, input.Rooms, requireCapacityCompliance: false);
        var known = Read(draft.RoomsJson).SelectMany(x => x.Occupants).ToDictionary(x => x.StudentUid, x => x.Name);
        foreach (var room in input.Rooms)
        {
            var original = baseline.Single(x => x.Id == room.Id);
            room.Name = original.Name; room.Building = original.Building;
            foreach (var occupant in room.Occupants)
            {
                if (!known.TryGetValue(occupant.StudentUid, out var name))
                {
                    var student = await _students.FindByExternalStudentIdAsync(occupant.StudentUid.ToString())
                        ?? throw new UserFriendlyException("A selected student no longer exists.");
                    name = $"{student.FirstName} {student.LastName}";
                }
                occupant.Name = name;
            }
        }
        draft.Save(JsonSerializer.Serialize(input.Rooms));
        await _drafts.UpdateAsync(draft, autoSave: true);
        return Map(draft);
    }
    public async Task<List<HousingWorkspaceChange>> PreviewAsync(int periodId)
    {
        var draft = await Find(periodId) ?? throw new UserFriendlyException("Refresh from Elements first.");
        var before = Read(draft.BaselineJson);
        var after = Read(draft.RoomsJson);
        var changes = Validate(before, after, requireCapacityCompliance: false);
        if (!_configuration.GetValue<bool>("Housing:EnableNonProductionWrites") &&
            !_configuration.GetValue<bool>("Housing:EnableProductionWrites")) return changes;
        if(!changes.Any(x=>x.Action is "Assign" or "Move" or "Remove" or "Rate review"))return changes;
        var pricing = await _elements.GetPricingAsync(periodId);
        var configuredRates = NeedsResidentialRates(before,after)
            ? (await SavedRatesAsync(periodId, pricing.TermCalendarId)).Rates : new List<HousingRateAmount>();
        var oldAssignments = before.SelectMany(room => room.Occupants.Select(o => (room, o)))
            .ToDictionary(x => x.o.StudentUid);
        var newAssignments = after.SelectMany(room => room.Occupants.Select(o => (room, o)))
            .ToDictionary(x => x.o.StudentUid);
        foreach (var (studentId, proposed) in newAssignments)
        {
            if (oldAssignments.TryGetValue(studentId, out var old) && old.room.Id == proposed.room.Id &&
                old.o.Rate == proposed.o.Rate && old.o.IntentionalSingle == proposed.o.IntentionalSingle) continue;
            IReadOnlyList<HousingChargeLine> lines;
            try
            {
                lines = HousingChargeCalculator.Quote(pricing.TermCalendarId, proposed.room.Building,
                    proposed.o.Rate, proposed.o.IntentionalSingle, pricing.Fees, configuredRates,
                    pricing.SingleTransactionDocumentId, pricing.SingleAccountsReceivableTypeId);
            }
            catch (ArgumentException e) { throw new UserFriendlyException(e.Message); }
            foreach (var line in lines)
                changes.Add(new HousingWorkspaceChange { Action = "Proposed charge",
                    Detail = $"{proposed.o.Name}: {line.Description} — {line.Amount:C2} (document {line.TransactionDocumentId})" });
        }
        foreach (var (studentId, old) in oldAssignments)
            if (!newAssignments.ContainsKey(studentId))
                changes.Add(new HousingWorkspaceChange { Action = "Proposed charge removal",
                    Detail = $"{old.o.Name}: All housing batch entries for this student and term will be removed; posted transactions will remain unchanged." });
        return changes;
    }
    [UnitOfWork(IsDisabled = true)]
    public Task<HousingWorkspaceState> ApplyAssignmentsAsync(ApplyHousingDraftInput input) => ApplyCoreAsync(input, null);

    private async Task<HousingWorkspaceState> ApplyCoreAsync(ApplyHousingDraftInput input, RecoverHousingDraftInput? recovery)
    {
        if (input.StudentUid.HasValue) return await SendSingleStudentAsync(input);
        using var preparation=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:false);
        if (!input.Confirmed) throw new UserFriendlyException("Review and confirm the Elements changes before applying them.");
        _writer.EnsureWriteEnabled();
        var draft = await Find(input.PeriodId) ?? throw new UserFriendlyException("Refresh from Elements first.");
        CheckRevision(draft, input.Revision);
        List<HousingWorkspaceRoom>? recoveryCurrent = null;
        List<int>? recoveryRemaining = null;
        List<int>? recoveryRemovals = null;
        List<HousingHistoricalAssignment> recoveryHistorical = [];
        Dictionary<int,string> recoveryBilling = [];
        var billingRecovery = false;
        var authoritative = recovery is null || HousingApplyProgress.Read(draft)?.AuthoritativeAssignments == true;
        if (recovery is null) EnsureEditable(draft);
        else
        {
            var review = await PrepareRecoveryAsync(draft);
            if (review.Preview.RunId != recovery.RunId || review.Preview.RecoveryRevision != recovery.RecoveryRevision || review.Preview.Mode != recovery.Mode ||
                review.Preview.RateRevision != recovery.RateRevision)
                throw new UserFriendlyException("The recovery preview changed. Review the live assignments again; the saved plan is unchanged.");
            recoveryCurrent = review.Current;
            recoveryRemaining = review.Remaining;
            recoveryHistorical = review.Historical;
            recoveryBilling = review.Billing;
            recoveryRemovals = review.Removals;
            billingRecovery = review.Preview.Mode is "billing" or "partial";
        }
        var before = Read(draft.BaselineJson);
        var after = Read(draft.RoomsJson);
        Validate(before, after);

        var capacityChanges=after.Where(room=>room.Capacity!=before.Single(x=>x.Id==room.Id).Capacity)
            .Select(room=>new HousingCapacityChange(room.Id,before.Single(x=>x.Id==room.Id).Capacity,room.Capacity)).ToList();
        // Notes stay in CampusFlow and do not prevent room/charge changes.
        var oldAssignments = before.SelectMany(room => room.Occupants.Select(o => (room, o)))
            .ToDictionary(x => x.o.StudentUid);
        var newAssignments = after.SelectMany(room => room.Occupants.Select(o => (room, o)))
            .ToDictionary(x => x.o.StudentUid);
        var roomChangedIds = oldAssignments.Keys.Union(newAssignments.Keys)
            .Where(id => !oldAssignments.TryGetValue(id, out var old) ||
                         !newAssignments.TryGetValue(id, out var desired) || old.room.Id != desired.room.Id)
            .Order().ToList();
        var changedIds = oldAssignments.Keys.Union(newAssignments.Keys)
            .Where(id => roomChangedIds.Contains(id) ||
                         oldAssignments[id].o.Rate != newAssignments[id].o.Rate ||
                         oldAssignments[id].o.IntentionalSingle != newAssignments[id].o.IntentionalSingle)
            .Order().ToList();
        var roomWriteIds = recoveryRemaining ?? changedIds.Where(newAssignments.ContainsKey).ToList();
        var roomRemovalIds = recoveryRemovals ?? changedIds;
        if (changedIds.Count == 0 && capacityChanges.Count == 0) return Map(draft);

        var pricing = changedIds.Count>0 ? await _elements.GetPricingAsync(input.PeriodId) : new HousingPricingContext(0,Array.Empty<HousingTermFee>(),0);
        var needsRates=NeedsResidentialRates(before,after);
        var savedRates = needsRates ? await SavedRatesAsync(input.PeriodId, pricing.TermCalendarId) : (Rates:new List<HousingRateAmount>(),Revision:"");
        if (savedRates.Revision != input.RateRevision)
            throw new UserFriendlyException("Housing fee amounts changed since the preview. Review charges again before applying.");
        var configuredRates = savedRates.Rates;
        var documents = changedIds.Count>0 ? HousingChargeCalculator.BillingDocumentIds(pricing) : Array.Empty<int>();
        var proposedCharges = new Dictionary<int, IReadOnlyList<HousingChargeLine>>();
        foreach (var id in changedIds)
        {
            if (newAssignments.TryGetValue(id, out var proposed))
            {
                try
                {
                    proposedCharges[id] = HousingChargeCalculator.Quote(pricing.TermCalendarId,
                        proposed.room.Building, proposed.o.Rate, proposed.o.IntentionalSingle,
                        pricing.Fees, configuredRates, pricing.SingleTransactionDocumentId,
                        pricing.SingleAccountsReceivableTypeId);
                }
                catch (ArgumentException e) { throw new UserFriendlyException(e.Message); }
            }
            else proposedCharges[id] = [];
            if (recovery is not null && !billingRecovery)
            {
                if (proposedCharges[id].Count != 0)
                    throw new UserFriendlyException("Commuter recovery cannot change charges. Review this housing plan separately.");
            }
            else if (!authoritative)
            {
                try { await _billingWriter.VerifyCanReconcileAsync(id, pricing.TermCalendarId, documents); }
                catch (InvalidOperationException error)
                {
                    throw new UserFriendlyException($"Housing billing review stopped before any assignment changed. {error.Message} The saved plan is retained.");
                }
            }
        }

        var sqlAlreadyCorrect=new HashSet<int>();var sqlDuplicateStudents=new HashSet<int>();
        if (authoritative)
        {
            // One SQL roster comparison per run, shared with capacity planning. The
            // reporting copy can lag, so finalize each delta against live state below.
            var snapshot=recoveryCurrent??await _elements.GetRoomsAsync(input.PeriodId);
            var sqlPlan=HousingAuthoritativeRecovery.Review(before,after,snapshot);
            sqlAlreadyCorrect=changedIds.Except(sqlPlan.Removals.Union(sqlPlan.Assignments)).ToHashSet();
            sqlDuplicateStudents=snapshot.SelectMany(r=>r.Occupants).GroupBy(o=>o.StudentUid).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
            roomRemovalIds=changedIds;roomWriteIds=changedIds.Where(newAssignments.ContainsKey).ToList();
            await ValidateTargetRoomLimitsAsync(input.PeriodId,after,changedIds,capacityChanges,snapshot);
        }
        else
        {
            var current = await _elements.GetRoomsAsync(input.PeriodId);
            if (!SameAssignments(recoveryCurrent ?? before, current))
                throw new UserFriendlyException("Elements assignments or room capacities changed since this draft was refreshed. Review and refresh before applying changes.");

            // The replica is only a first check. Confirm every affected student through the live API.
            var expectedAssignments = (recoveryCurrent ?? before).SelectMany(room => room.Occupants.Select(o => (room, o)))
                .ToDictionary(x => x.o.StudentUid);
            foreach (var id in changedIds)
            {
                var actual = await _writer.GetEffectiveAssignedRoomAsync(id, input.PeriodId);
                if (!expectedAssignments.TryGetValue(id, out var old))
                {
                    if (actual is not null)
                        throw new UserFriendlyException("A student has a new Elements assignment. Refresh the draft before applying changes.");
                }
                else if (actual is null || !SameRoom(actual.Value, old.room))
                    throw new UserFriendlyException("A student's Elements room differs from the saved baseline. Refresh the draft before applying changes.");
            }

            var touchedRoomIds=roomChangedIds.SelectMany(id=>new[]{oldAssignments.TryGetValue(id,out var old)?old.room.Id:0,newAssignments.TryGetValue(id,out var desired)?desired.room.Id:0})
                .Concat(capacityChanges.Select(x=>x.RoomId)).Where(x=>x>0).ToHashSet();
            try
            {
                await _writer.VerifyRoomsAsync(input.PeriodId,(recoveryCurrent ?? before).Where(x=>touchedRoomIds.Contains(x.Id)).ToList());
            }
            catch (InvalidOperationException error)
            {
                Logger.LogWarning(error,"Housing room verification stopped before the apply was claimed for period {PeriodId}.",input.PeriodId);
                throw new UserFriendlyException("The Elements room or its occupants could not be verified. No assignments or charges were changed. Your saved plan is retained; review the current Elements assignments before trying again.");
            }
        }
        await preparation.CompleteAsync();
        var run=Guid.NewGuid();
        using(var claim=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true))
        {
            var latest=await Find(input.PeriodId)??throw new UserFriendlyException("The draft no longer exists.");
            CheckRevision(latest,input.Revision);
            if (recovery is null) EnsureEditable(latest);
            else
            {
                var previous = HousingApplyProgress.Read(latest);
                if (previous is null || !previous.CanRecover(Clock.Now) || previous.RunId != recovery.RunId ||
                    previous.BeforeJson != latest.BaselineJson || previous.DesiredJson != latest.RoomsJson)
                    throw new UserFriendlyException("Housing recovery ownership changed. Review again.");
                if(previous.IsInterrupted(Clock.Now))
                { previous.Status="Needs review";previous.FailureCode="Interrupted";previous.FinishedAt=Clock.Now; }
                HousingApplyProgress.Archive(latest, previous);
            }
            if(latest.RoomsJson!=draft.RoomsJson||latest.BaselineJson!=draft.BaselineJson ||
                (needsRates && (await SavedRatesAsync(input.PeriodId,pricing.TermCalendarId)).Revision!=input.RateRevision))
                throw new UserFriendlyException("The housing draft or fees changed. Review again.");
            new HousingApplyProgress{AuthoritativeAssignments=authoritative,RunId=run,StartedAt=Clock.Now,UserId=CurrentUser.Id,BeforeJson=latest.BaselineJson,DesiredJson=latest.RoomsJson,
                RecoveryOfRunId=recovery?.RunId,RecoveryMode=recovery?.Mode,ReviewReason=recovery?.Reason.Trim(),
                PlannedWorkKeys=roomRemovalIds.Select(id=>"remove:"+id).Concat(roomWriteIds.Where(newAssignments.ContainsKey).Select(id=>"assign:"+id))
                    .Concat(changedIds.Select(id=>"bill:"+id)).Concat(capacityChanges.Any(x=>x.Capacity>x.PreviousCapacity)?new[]{"capacity:increase"}:Array.Empty<string>())
                    .Concat(capacityChanges.Any(x=>x.Capacity<x.PreviousCapacity)?new[]{"capacity:decrease"}:Array.Empty<string>()).Distinct().ToList()}.Save(latest);
            await _drafts.UpdateAsync(latest,autoSave:true);await claim.CompleteAsync();
        }
        async Task Record(string operation)
        {
            using var unit=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true);
            var latest=await Find(input.PeriodId)??throw new InvalidOperationException("The apply draft disappeared.");
            var progress=HousingApplyProgress.Read(latest);
            if(progress?.RunId!=run||progress.Status!="Running")throw new InvalidOperationException("Housing apply ownership changed.");
            progress.Record(operation);progress.UpdatedAt=Clock.Now;progress.Save(latest);await _drafts.UpdateAsync(latest,autoSave:true);await unit.CompleteAsync();
        }
        var failedStudents=new HashSet<int>();var roomsAlreadyCorrect=new HashSet<int>();
        async Task<bool> TryStudent(int studentUid,Func<Task> action)
        {
            try { await action();return true; }
            catch(Exception error) when(error is InvalidOperationException or System.Net.Http.HttpRequestException or TimeoutException)
            {
                // Older reviewed protocols retain their original stop-and-review behavior.
                if(!authoritative)throw;
                using var unit=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true);
                var latest=await Find(input.PeriodId)??throw new InvalidOperationException("The apply draft disappeared.");
                var progress=HousingApplyProgress.Read(latest);
                if(progress?.RunId!=run||progress.Status!="Running")throw new InvalidOperationException("Housing apply ownership changed.");
                progress.Fail(error);progress.UpdatedAt=Clock.Now;progress.Save(latest);
                await _drafts.UpdateAsync(latest,autoSave:true);await unit.CompleteAsync();
                failedStudents.Add(studentUid);return false;
            }
        }
        try
        {
            // Shared capacity changes must be confirmed before dependent room assignments.
            var increases=capacityChanges.Where(x=>x.Capacity>x.PreviousCapacity).ToList();
            if(increases.Count>0){await Record("Starting capacity increases");await _writer.UpdateCapacitiesAsync(input.PeriodId,increases);await Record("Capacity increases verified");}
            foreach(var id in roomRemovalIds.Where(id => authoritative || oldAssignments.ContainsKey(id)).OrderByDescending(sqlAlreadyCorrect.Contains))
            {
                if(authoritative)
                {
                    await Record($"Starting current room check for {id}");
                    (string Building,string Room)? actual=null;
                    if(!await TryStudent(id,async ()=>{actual=await _writer.GetEffectiveAssignedRoomAsync(id,input.PeriodId);}))continue;
                    if(actual is not null&&newAssignments.TryGetValue(id,out var wanted)&&SameRoom(actual.Value,wanted.room)&&!sqlDuplicateStudents.Contains(id))
                    {roomsAlreadyCorrect.Add(id);await Record($"Existing room retained for {id}");continue;}
                    if(actual is null&&!sqlDuplicateStudents.Contains(id))
                    {await Record($"Previous room already absent for {id}");continue;}
                }
                await Record($"Starting room removal for {id}");
                if(await TryStudent(id,async ()=>
                {
                    if(authoritative)await _writer.ClearAssignmentsAsync(id,input.PeriodId);
                    else await _writer.DeallocateAsync(id,input.PeriodId,oldAssignments[id].room.Id);
                    if(await _writer.GetEffectiveAssignedRoomAsync(id,input.PeriodId) is not null)
                        throw new InvalidOperationException("Room removal was not confirmed.");
                }))await Record($"Room removal verified for {id}");
            }
            var decreases=capacityChanges.Where(x=>x.Capacity<x.PreviousCapacity).ToList();
            if(decreases.Count>0){await Record("Starting capacity decreases");await _writer.UpdateCapacitiesAsync(input.PeriodId,decreases);await Record("Capacity decreases verified");}
            foreach(var id in roomWriteIds.Where(id=>newAssignments.ContainsKey(id)&&!failedStudents.Contains(id)&&!roomsAlreadyCorrect.Contains(id)))
            {
                foreach(var historical in recoveryHistorical.Where(x=>x.StudentUid==id))
                {
                    await Record($"Starting historical room deallocation for {id}, deleted room {historical.PeriodRoomId}");
                    await _writer.ClearHistoricalAssignmentAsync(historical);
                    await Record($"Historical room deallocation acknowledged for {id}, deleted room {historical.PeriodRoomId}");
                }
                await Record($"Starting room assignment for {id}");
                if(await TryStudent(id,async ()=>
                {
                    var room=newAssignments[id].room;await _writer.AssignAsync(id,input.PeriodId,room.Id);
                    var confirmed=await _writer.GetEffectiveAssignedRoomAsync(id,input.PeriodId);
                    if(confirmed is null||!SameRoom(confirmed.Value,room))throw new InvalidOperationException("New room assignment was not confirmed.");
                }))await Record($"Room assignment verified for {id}");
            }
            using var billingRun=(recovery is not null&&!billingRecovery)||changedIds.All(failedStudents.Contains)?null:_billingWriter.BeginRun();
            foreach(var id in changedIds.Where(id=>!failedStudents.Contains(id)))
            {
                await Record($"Starting charge reconciliation for {id}");
                if(recovery is not null && !billingRecovery)
                {
                    if(await TryStudent(id,async ()=>
                    {
                        var assigned=await _writer.GetEffectiveAssignedRoomAsync(id,input.PeriodId);
                        if(assigned is null||!SameRoom(assigned.Value,newAssignments[id].room))
                            throw new InvalidOperationException("The recovered commuter assignment changed before charge reconciliation.");
                    }))await Record($"Existing billing preserved for {id}; zero-charge commuter recovery");
                    continue;
                }
                if(await TryStudent(id,async ()=>
                {
                    try
                    {
                        if(billingRecovery && !authoritative)
                        {
                            var live=await _writer.GetEffectiveAssignedRoomAsync(id,input.PeriodId);
                            if(newAssignments.TryGetValue(id,out var target)?live is null||!SameRoom(live.Value,target.room):live is not null)
                                throw new InvalidOperationException("The completed assignment changed before reviewed billing reconciliation.");
                            await _billingWriter.ReconcileReviewedAsync(id,pricing.TermCalendarId,proposedCharges[id],documents,recoveryBilling[id]);
                        }
                        else await _billingWriter.ReconcileAsync(id,pricing.TermCalendarId,proposedCharges[id],documents);
                    }
                    catch(InvalidOperationException error)
                    {
                        Logger.LogWarning(error,"Housing billing reconciliation stopped for run {RunId}.",run);
                        throw new HousingPreflightException("billing-review");
                    }
                }))await Record($"Charges verified for {id}");
            }
            using var finish=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true);
            var latest=await Find(input.PeriodId)??throw new InvalidOperationException("The draft disappeared.");
            var progress=HousingApplyProgress.Read(latest)??throw new InvalidOperationException("Apply history is missing.");
            if(progress.RunId!=run)throw new InvalidOperationException("Housing apply ownership changed.");
            progress.Status=progress.Failures.Count>0?"Needs review":"Completed";progress.FinishedAt=Clock.Now;progress.CurrentWorkKey=null;
            progress.CurrentStage=progress.Failures.Count>0?"Finished with failures; review and retry remaining work":"All room changes and housing charges verified";
            progress.Save(latest);
            if(progress.Status=="Completed")latest.Refresh(JsonSerializer.Serialize(after),Clock.Now);
            await _drafts.UpdateAsync(latest,autoSave:true);await finish.CompleteAsync();return Map(latest);
        }
        catch(Exception error)
        {
            using var failed=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true);
            var latest=await Find(input.PeriodId);var progress=latest is null?null:HousingApplyProgress.Read(latest);
            if(progress?.RunId==run){progress.Status="Needs review";progress.Fail(error);progress.FinishedAt=Clock.Now;progress.Save(latest!);await _drafts.UpdateAsync(latest!,autoSave:true);await failed.CompleteAsync();}
            throw new UserFriendlyException($"The apply did not finish. {HousingApplyFailure.Description(HousingApplyFailure.Code(error))} The saved plan is retained. Review recovery before another attempt. Reference: {run}.");
        }
    }
    public async Task<List<HousingStudentOption>> SearchStudentsAsync(string query, int periodId)
    {
        Tenant();
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2) return [];
        return await _elements.SearchStudentsAsync(query.Trim(), periodId);
    }
    public async Task<HousingTermCopyPreview> PreviewTermCopyAsync(int sourcePeriodId, int destinationPeriodId)
    {
        var (preview, _, _, _, _) = await PrepareTermCopyAsync(sourcePeriodId, destinationPeriodId);
        return preview;
    }

    [UnitOfWork(IsDisabled = true)]
    public async Task<HousingWorkspaceState> CopyTermDraftAsync(CopyHousingTermInput input)
    {
        if (!input.Confirmed) throw new UserFriendlyException("Confirm the reviewed term copy before creating the draft.");
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var (preview, destination, copied, sourceRates, destinationTermId) =
            await PrepareTermCopyAsync(input.SourcePeriodId, input.DestinationPeriodId);
        if (input.ExpectedStudents != preview.StudentsToCopy ||
            input.ExpectedFeeRevision != preview.FeeRevision ||
            input.ExpectedCopyRevision != preview.CopyRevision)
            throw new UserFriendlyException("The source assignments or fee amounts changed. Preview the term copy again.");
        var draft = new HousingAssignmentDraft(GuidGenerator.Create(), Tenant(), input.DestinationPeriodId,
            JsonSerializer.Serialize(destination), Clock.Now);
        draft.Save(JsonSerializer.Serialize(copied));
        await _drafts.InsertAsync(draft, autoSave: true);
        await _rateSchedules.InsertAsync(new HousingRateSchedule(GuidGenerator.Create(), Tenant(),
            input.DestinationPeriodId, destinationTermId, sourceRates.RatesJson), autoSave: true);
        await uow.CompleteAsync();
        return Map(draft);
    }

    private async Task<(HousingTermCopyPreview Preview, List<HousingWorkspaceRoom> Destination,
        List<HousingWorkspaceRoom> Copied, HousingRateSchedule SourceRates, int DestinationTermId)>
        PrepareTermCopyAsync(int sourcePeriodId, int destinationPeriodId)
    {
        Tenant();
        if (sourcePeriodId <= 0 || destinationPeriodId <= 0 || sourcePeriodId == destinationPeriodId)
            throw new UserFriendlyException("Choose two different housing periods.");
        var periods = await _elements.GetPeriodsAsync();
        var sourcePeriod = periods.SingleOrDefault(x => x.Id == sourcePeriodId);
        var destinationPeriod = periods.SingleOrDefault(x => x.Id == destinationPeriodId);
        if (sourcePeriod is null || destinationPeriod is null)
            throw new UserFriendlyException("One of the housing periods is no longer available.");
        if (await Find(destinationPeriodId) is not null)
            throw new UserFriendlyException("The destination already has a CampusFlow draft. A term can be copied only once; review the existing draft instead.");
        var sourceRates = await _rateSchedules.FindAsync(x => x.TenantId == CurrentTenant.Id && x.PeriodId == sourcePeriodId)
            ?? throw new UserFriendlyException("Save the source term's fee amounts before copying it.");
        if (await _rateSchedules.FindAsync(x => x.TenantId == CurrentTenant.Id && x.PeriodId == destinationPeriodId) is not null)
            throw new UserFriendlyException("The destination already has fee amounts. Review them instead of copying over them.");
        HousingPricingContext sourcePricing, destinationPricing;
        try
        {
            sourcePricing = await _elements.GetPricingAsync(sourcePeriodId);
            destinationPricing = await _elements.GetPricingAsync(destinationPeriodId);
        }
        catch (InvalidOperationException exception) { throw new UserFriendlyException(exception.Message); }
        if (sourceRates.TermCalendarId != sourcePricing.TermCalendarId)
            throw new UserFriendlyException("The source fee amounts are for a different term.");
        var sourceAmounts = JsonSerializer.Deserialize<List<HousingRateAmount>>(sourceRates.RatesJson) ?? [];
        IReadOnlyList<HousingRateDefinition> destinationDefinitions;
        try { destinationDefinitions = HousingChargeCalculator.GetRateDefinitions(destinationPricing.TermCalendarId); }
        catch (ArgumentException exception) { throw new UserFriendlyException(exception.Message); }
        var sourceKeys = sourceAmounts.Select(x => (x.Building, x.RateChoice)).ToHashSet();
        var destinationKeys = destinationDefinitions.Select(x => (x.Building, x.RateChoice)).ToHashSet();
        if (sourceKeys.Count != sourceAmounts.Count || !sourceKeys.SetEquals(destinationKeys) ||
            sourceAmounts.Any(x => x.BaseAmount <= 0 || x.SingleSurchargeAmount <= 0))
            throw new UserFriendlyException("The destination term has different fee choices. Review its rate setup before copying.");
        var source = await _elements.GetRoomsAsync(sourcePeriodId);
        var destination = await _elements.GetRoomsAsync(destinationPeriodId);
        var sourceDraft = await Find(sourcePeriodId);
        List<HousingWorkspaceRoom> copied;
        try { copied = HousingTermCopyPlanner.Copy(source, destination,
                sourceDraft is null ? null : Read(sourceDraft.BaselineJson)); }
        catch (ArgumentException exception) { throw new UserFriendlyException(exception.Message); }
        var preview = new HousingTermCopyPreview
        {
            SourcePeriodId = sourcePeriodId, DestinationPeriodId = destinationPeriodId,
            SourcePeriodName = sourcePeriod.Name, DestinationPeriodName = destinationPeriod.Name,
            StudentsToCopy = copied.Sum(room => room.Occupants.Count), DestinationRooms = destination.Count,
            IntentionalSinglesToReview = copied.Sum(room => room.Occupants.Count(x => x.IntentionalSingle)),
            FeesToCopy = sourceAmounts.Select(x => new HousingTermCopyFeeAmount { Building = x.Building,
                RateChoice = x.RateChoice, BaseAmount = x.BaseAmount,
                SingleSurchargeAmount = x.SingleSurchargeAmount }).ToList(),
            FeeRevision = sourceRates.ConcurrencyStamp,
            CopyRevision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(copied)))),
            Warning = "This creates an assignment draft and copies fee amounts in CampusFlow only. It does not change Elements. Applied rate and intentional-single choices carry forward; unknown choices require review. Review all copied fees before applying charges."
        };
        return (preview, destination, copied, sourceRates, destinationPricing.TermCalendarId);
    }
    private static bool NeedsResidentialRates(List<HousingWorkspaceRoom> before,List<HousingWorkspaceRoom> after)
    {
        var old=before.SelectMany(r=>r.Occupants.Select(o=>(r,o))).ToDictionary(x=>x.o.StudentUid);
        return after.Where(r=>!StudentHousingEligibility.IsCommuterBuilding(r.Building)).Any(r=>r.Occupants.Any(o=>
            !old.TryGetValue(o.StudentUid,out var previous)||previous.r.Id!=r.Id||previous.o.Rate!=o.Rate||previous.o.IntentionalSingle!=o.IntentionalSingle));
    }
    private void EnsureEditable(HousingAssignmentDraft draft,bool refreshing=false)
    {
        try
        {
            var dispatch=HousingRecoveryDispatch.Read(draft);
            if(dispatch?.IsActive(draft,Clock.Now)==true && dispatch.Id!=HousingRecoveryDispatch.CurrentExecutionId)
                throw new InvalidOperationException("Housing work is queued or running. Wait for its status before editing or refreshing the saved plan.");
            HousingApplyProgress.EnsureEditable(draft,Clock.Now,refreshing);
        }
        catch(InvalidOperationException e) { throw new UserFriendlyException(e.Message); }
    }
    private static void CheckRevision(HousingAssignmentDraft draft, string? revision)
    {
        if (draft.ConcurrencyStamp != revision) throw new UserFriendlyException("Another user changed this draft. Reload before continuing.");
    }
    private static List<HousingWorkspaceChange> Validate(List<HousingWorkspaceRoom> before, List<HousingWorkspaceRoom> after,
        bool requireCapacityCompliance = true)
    {
        try { return HousingWorkspacePlanner.Compare(before, after, requireCapacityCompliance); }
        catch (ArgumentException e) { throw new UserFriendlyException(e.Message); }
    }
    private static List<HousingWorkspaceRoom> Read(string json) => JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(json)!;
    private static bool SameRoom((string Building, string Room) actual, HousingWorkspaceRoom expected) =>
        string.Equals(actual.Building.Trim(), expected.Building.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(actual.Room.Trim(), expected.Name.Trim(), StringComparison.OrdinalIgnoreCase);
    private static bool SameAssignments(List<HousingWorkspaceRoom> before, List<HousingWorkspaceRoom> current) =>
        before.Count == current.Count && before.All(room =>
        {
            var found = current.SingleOrDefault(x => x.Id == room.Id);
            return found is not null && found.Capacity == room.Capacity &&
                   room.Occupants.Select(x => x.StudentUid).Order()
                       .SequenceEqual(found.Occupants.Select(x => x.StudentUid).Order());
        });
    public async Task<HousingWorkspaceState?> GetProgressAsync(int periodId)
    {
        Tenant();
        var draft=await Find(periodId);if(draft is null)return null;
        var result=Map(draft);result.Rooms=[];result.BaselineRooms=[];return result;
    }
    private HousingWorkspaceState Map(HousingAssignmentDraft x)
    {
        var progress=HousingApplyProgress.Read(x);var dispatch=HousingRecoveryDispatch.Read(x);
        var single=HousingApplyProgress.Read(x,HousingApplyProgress.SingleKey);
        var shown=dispatch?.Mode=="single"?(single?.RunId==dispatch.Id?single:null):progress;
        var people=Read(x.RoomsJson).Concat(Read(x.BaselineJson)).SelectMany(r=>r.Occupants).GroupBy(o=>o.StudentUid).ToDictionary(g=>g.Key,g=>g.First().Name);
        var failures=shown?.Failures.Select(f=>new HousingWorkFailure {WorkKey=f.WorkKey,Stage=f.Stage,StudentUid=f.StudentUid,
            StudentName=f.StudentUid is int id&&people.TryGetValue(id,out var name)?name:shown.StudentName,Code=f.Code,Message=f.Message}).ToList()??[];
        var active=dispatch?.IsActive(x,Clock.Now)==true;
        var failedBeforeApply=dispatch is {Status:"Failed",Mode:"apply"} &&
            (progress is null || progress.StartedAt<dispatch.StartedAt);
        return new()
        { Id=x.Id,PeriodId=x.PeriodId,Revision=x.ConcurrencyStamp,RefreshedAt=x.RefreshedAt,Rooms=Read(x.RoomsJson),BaselineRooms=Read(x.BaselineJson),
            ApplyStatus=active?dispatch!.Status:failedBeforeApply?"Failed":progress?.Status,ApplyRunId=progress?.RunId,
            ApplyFailure=failedBeforeApply?dispatch!.Message??"Housing checks failed before any room or charge was changed. Review the saved plan before trying again.":progress?.IsInterrupted(Clock.Now)==true?"The previous recovery stopped reporting progress. Review the live assignments before resuming the saved plan.":progress?.Status=="Needs review"?HousingApplyFailure.Description(progress.FailureCode):null,
            RecoveryAvailable=!active && progress?.CanRecover(Clock.Now)==true,
            ProgressTotal=shown?.PlannedWorkKeys.Count??0,ProgressCompleted=shown?.CompletedWorkKeys.Count??0,
            ProgressPercent=shown?.PlannedWorkKeys.Count>0?Math.Min(100,(shown.CompletedWorkKeys.Count*100)/shown.PlannedWorkKeys.Count):0,
            CurrentStep=shown?.CurrentStage,FailedWork=failures,SingleSendStudentUid=shown?.StudentUid,
            StudentSends=HousingSingleSendHistory.Read(x).Select(send=>{send.StudentName=people.TryGetValue(send.StudentUid,out var n)?n:send.StudentName;return send;}).ToList(),
            RecoveryJobId=dispatch?.Id,RecoveryJobMode=dispatch?.Mode,VerifiedRoomOperations=progress?.Operations.Count(o=>o.StartsWith("Room removal verified for ",StringComparison.Ordinal)||o.StartsWith("Room assignment verified for ",StringComparison.Ordinal))??0,RecoveryJobStatus=dispatch?.Status,RecoveryJobMessage=dispatch?.Message,
            RecoveryAssignmentsVerified=progress?.Operations.Count(o=>o.StartsWith("Room assignment verified for ",StringComparison.Ordinal))??0
        };
    }
}
