using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using CampusFlow.StudentInformationSystems;
using Volo.Abp;
using Volo.Abp.Uow;

namespace CampusFlow.Housing;

public partial class HousingWorkspaceAppService
{
    private async Task<(HousingAssignmentDraft Draft,HousingWorkspaceRoom? Room,HousingWorkspaceOccupant Person,
        HousingPricingContext Pricing,IReadOnlyList<HousingChargeLine> Charges,string Review)> PrepareStudentAsync(ApplyHousingDraftInput input)
    {
        Tenant();_writer.EnsureWriteEnabled();
        if(input.StudentUid is not >0 || (input.RemoveAssignment ? input.RoomId.HasValue : input.RoomId is not >0) || input.Notes?.Length>2000)
            throw new UserFriendlyException("Choose a student and room before sending this assignment.");
        var draft=await Find(input.PeriodId)??throw new UserFriendlyException("Load the housing period first.");
        CheckRevision(draft,input.Revision);
        var dispatch=HousingRecoveryDispatch.Read(draft);
        if(dispatch?.IsActive(draft,Clock.Now)==true && dispatch.Id!=HousingRecoveryDispatch.CurrentExecutionId)
            throw new UserFriendlyException("Housing work is already running. Wait for it to finish before sending another assignment.");
        if(HousingApplyProgress.Read(draft)?.Status=="Running")
            throw new UserFriendlyException("Housing work must stop before sending an individual assignment.");
        var room=input.RemoveAssignment ? null : (await _elements.GetRoomsAsync(input.PeriodId)).SingleOrDefault(x=>x.Id==input.RoomId)
            ??throw new UserFriendlyException("This room is no longer available in Elements.");
        if(room is not null && room.Occupants.Count(x=>x.StudentUid!=input.StudentUid)>=room.Capacity)
            throw new UserFriendlyException("This room is full. Choose another room or update its capacity before sending the assignment.");
        if(room is not null && (!Read(draft.RoomsJson).Any(x=>x.Id==room.Id)||!Read(draft.BaselineJson).Any(x=>x.Id==room.Id)))
            throw new UserFriendlyException("Refresh the room catalog before sending to this new room.");
        var student=await _students.FindByExternalStudentIdAsync(input.StudentUid.Value.ToString())
            ??throw new UserFriendlyException("The student could not be found in Elements.");
        var person=new HousingWorkspaceOccupant {StudentUid=input.StudentUid.Value,Name=string.Join(" ",new[]{student.PreferredName??student.FirstName,student.LastName}),
            Rate=input.Rate??"Standard",IntentionalSingle=input.IntentionalSingle,Notes=input.Notes??""};
        var pricing=await _elements.GetPricingAsync(input.PeriodId);
        var rates=room is null || StudentHousingEligibility.IsCommuterBuilding(room.Building)?(Rates:new List<HousingRateAmount>(),Revision:""):
            await SavedRatesAsync(input.PeriodId,pricing.TermCalendarId);
        IReadOnlyList<HousingChargeLine> charges;
        try{charges=room is null ? [] : HousingChargeCalculator.Quote(pricing.TermCalendarId,room.Building,person.Rate,person.IntentionalSingle,
            pricing.Fees,rates.Rates,pricing.SingleTransactionDocumentId,pricing.SingleAccountsReceivableTypeId);}
        catch(ArgumentException e){throw new UserFriendlyException(e.Message);}
        var review=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {Tenant=Tenant(),User=CurrentUser.Id,input.PeriodId,input.StudentUid,input.RemoveAssignment,Room=room?.Id,person.Rate,person.IntentionalSingle,person.Notes,pricing.TermCalendarId,
                rates.Revision,Charges=charges}))));
        return(draft,room,person,pricing,charges,review);
    }
    public async Task<HousingSingleSendPreview> PreviewStudentAsync(ApplyHousingDraftInput input)
    {
        var prepared=await PrepareStudentAsync(input);
        return new(){StudentName=prepared.Person.Name,Room=prepared.Room is null ? "No housing assignment (remove housing)" : prepared.Room.Building+" / "+prepared.Room.Name,
            Charges=prepared.Charges.Sum(x=>x.Amount),ReviewVersion=prepared.Review};
    }
    private async Task<HousingWorkspaceState> SendSingleStudentAsync(ApplyHousingDraftInput input)
    {
        if(!input.Confirmed)throw new UserFriendlyException("Confirm this student's assignment and housing charges before sending.");
        using var preparation=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:false);
        var target=await PrepareStudentAsync(input);
        if(target.Review!=input.SingleReviewVersion)throw new UserFriendlyException("The assignment or fee amounts changed. Review this student again before sending.");
        var dispatch=HousingRecoveryDispatch.Read(target.Draft);
        if(dispatch?.Mode!="single" || dispatch.Id!=HousingRecoveryDispatch.CurrentExecutionId || dispatch.UserId!=CurrentUser.Id)
            throw new UserFriendlyException("Use Send to Elements to queue this assignment.");
        var run=dispatch.Id;
        var uid=target.Person.StudentUid;
        var progress=new HousingApplyProgress{RunId=run,StudentUid=uid,StudentName=target.Person.Name,Status="Running",StartedAt=Clock.Now,UserId=CurrentUser.Id,
            BeforeJson=target.Draft.BaselineJson,DesiredJson=target.Draft.RoomsJson,
            PlannedWorkKeys=input.RemoveAssignment ? ["remove:"+uid,"bill:"+uid] : ["remove:"+uid,"assign:"+uid,"bill:"+uid]};
        progress.Save(target.Draft,HousingApplyProgress.SingleKey);await _drafts.UpdateAsync(target.Draft,autoSave:true);await preparation.CompleteAsync();
        async Task Record(string text)
        {
            using var unit=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true);
            var draft=await Find(input.PeriodId)??throw new InvalidOperationException("The housing draft disappeared.");
            var current=HousingApplyProgress.Read(draft,HousingApplyProgress.SingleKey);
            if(current?.RunId!=run||current.Status!="Running")throw new InvalidOperationException("The individual send ownership changed.");
            current.Record(text);current.UpdatedAt=Clock.Now;current.Save(draft,HousingApplyProgress.SingleKey);
            await _drafts.UpdateAsync(draft,autoSave:true);await unit.CompleteAsync();
        }
        try
        {
            await Record("Starting room removal for "+uid);
            var live=await _writer.GetEffectiveAssignedRoomAsync(uid,input.PeriodId);
            var atTarget=live is not null && target.Room is not null && SameRoom(live.Value,target.Room);
            if(!atTarget)
            {
                if(live is not null)await _writer.ClearAssignmentsAsync(uid,input.PeriodId);
                if(await _writer.GetEffectiveAssignedRoomAsync(uid,input.PeriodId) is not null)
                    throw new InvalidOperationException("The previous room removal was not confirmed.");
            }
            await Record("Room removal verified for "+uid);
            if(target.Room is not null)
            {
                await Record("Starting room assignment for "+uid);
                if(!atTarget)await _writer.AssignAsync(uid,input.PeriodId,target.Room.Id);
                live=await _writer.GetEffectiveAssignedRoomAsync(uid,input.PeriodId);
                if(live is null||!SameRoom(live.Value,target.Room))throw new InvalidOperationException("The individual room assignment was not confirmed.");
                await Record("Room assignment verified for "+uid);
            }
            await Record("Starting charge reconciliation for "+uid);
            using var billingRun=_billingWriter.BeginRun();
            await _billingWriter.ReconcileAsync(uid,target.Pricing.TermCalendarId,target.Charges,HousingChargeCalculator.BillingDocumentIds(target.Pricing));
            await Record("Charges verified for "+uid);
            using var finish=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true);
            var latest=await Find(input.PeriodId)??throw new InvalidOperationException("The housing draft disappeared.");
            var sent=HousingApplyProgress.Read(latest,HousingApplyProgress.SingleKey);
            if(sent?.RunId!=run)throw new InvalidOperationException("The individual send ownership changed.");
            latest.CommitStudent(uid,target.Room?.Id,target.Person,Clock.Now);
            sent.Status="Completed";sent.FinishedAt=Clock.Now;sent.CurrentStage=input.RemoveAssignment ? "Housing removal and charge removal verified" : "Assignment and housing charges verified";
            sent.Save(latest,HousingApplyProgress.SingleKey);await _drafts.UpdateAsync(latest,autoSave:true);await finish.CompleteAsync();return Map(latest);
        }
        catch(Exception error)
        {
            using var failed=_unitOfWorkManager.Begin(requiresNew:true,isTransactional:true);
            var latest=await Find(input.PeriodId);var sent=latest is null?null:HousingApplyProgress.Read(latest,HousingApplyProgress.SingleKey);
            if(sent?.RunId==run)
            {sent.Status="Needs review";sent.Fail(error);sent.FinishedAt=Clock.Now;sent.Save(latest!,HousingApplyProgress.SingleKey);await _drafts.UpdateAsync(latest!,autoSave:true);await failed.CompleteAsync();}
            throw new UserFriendlyException("This student's send could not be completed. "+HousingApplyFailure.Description(HousingApplyFailure.Code(error))+" Other saved assignments are retained. Retry this student after reviewing the result.");
        }
    }
}
