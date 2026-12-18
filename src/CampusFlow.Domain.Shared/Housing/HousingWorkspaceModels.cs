using System;
using System.Collections.Generic;

namespace CampusFlow.Housing;

public class HousingPeriodOption
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public class HousingPeriodSetup
{
    public int PeriodId { get; set; }
    public string PeriodName { get; set; } = "";
    public int MasterCommuterRoomCount { get; set; }
    public int PeriodCommuterRoomCount { get; set; }
    public List<string> MissingCommuterRooms { get; set; } = [];
}

public class HousingStudentOption
{
    public int StudentUid { get; set; }
    public string StudentId { get; set; } = "";
    public string Name { get; set; } = "";
    public string MiddleName { get; set; } = "";
    public string ApplicantStatus { get; set; } = "";
    public string Campus { get; set; } = "";
    public string CurrentRoom { get; set; } = "";
}

public class StudentHousingAssignment
{
    public string PeriodName { get; set; } = "";
    public string Building { get; set; } = "";
    public string Room { get; set; } = "";
    public List<string> Roommates { get; set; } = [];
}

public class HousingWorkspaceRoom
{
    public int Id { get; set; }
    public string Building { get; set; } = "";
    public string Name { get; set; } = "";
    public int Capacity { get; set; }
    public List<HousingWorkspaceOccupant> Occupants { get; set; } = [];
}

public class HousingWorkspaceOccupant
{
    public int StudentUid { get; set; }
    public string Name { get; set; } = "";
    public bool IntentionalSingle { get; set; }
    public string Rate { get; set; } = "Standard";
    public string Notes { get; set; } = "";
}

public sealed record HousingCapacityChange(int RoomId, int PreviousCapacity, int Capacity);

public class HousingWorkspaceState
{
    public Guid Id { get; set; }
    public string Revision { get; set; } = "";
    public int PeriodId { get; set; }
    public DateTime RefreshedAt { get; set; }
    public string? ApplyStatus { get; set; }
    public Guid? ApplyRunId { get; set; }
    public string? ApplyFailure { get; set; }
    public bool RecoveryAvailable { get; set; }
    public Guid? RecoveryJobId { get; set; }
    public string? RecoveryJobStatus { get; set; }
    public string? RecoveryJobMode { get; set; }
    public int VerifiedRoomOperations { get; set; }
    public string? RecoveryJobMessage { get; set; }
    public int RecoveryAssignmentsVerified { get; set; }
    public int ProgressTotal { get; set; }
    public int ProgressCompleted { get; set; }
    public int ProgressPercent { get; set; }
    public string? CurrentStep { get; set; }
    public List<HousingWorkFailure> FailedWork { get; set; } = [];
    public int? SingleSendStudentUid { get; set; }
    public List<HousingStudentSendResult> StudentSends { get; set; } = [];
    public List<HousingWorkspaceRoom> Rooms { get; set; } = [];
    // Server-owned refresh baseline, retained when an occupant is removed in the draft.
    public List<HousingWorkspaceRoom> BaselineRooms { get; set; } = [];
}

public class HousingWorkspaceChange
{
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
}

public class ApplyHousingDraftInput
{
    public int PeriodId { get; set; }
    public string Revision { get; set; } = "";
    public string RateRevision { get; set; } = "";
    public bool Confirmed { get; set; }
    public int? StudentUid { get; set; }
    public int? RoomId { get; set; }
    public bool RemoveAssignment { get; set; }
    public string? Rate { get; set; }
    public bool IntentionalSingle { get; set; }
    public string? Notes { get; set; }
    public string? SingleReviewVersion { get; set; }
}

public class HousingSingleSendPreview
{
    public string StudentName { get; set; } = "";
    public string Room { get; set; } = "";
    public decimal Charges { get; set; }
    public string ReviewVersion { get; set; } = "";
}

public class HousingWorkFailure
{
    public string WorkKey { get; set; } = "";
    public string Stage { get; set; } = "";
    public int? StudentUid { get; set; }
    public string? StudentName { get; set; }
    public string Message { get; set; } = "";
    public string Code { get; set; } = "";
}

public class HousingRecoveryPreview
{
    public int PeriodId { get; set; }
    public Guid RunId { get; set; }
    public string Revision { get; set; } = "";
    public string RecoveryRevision { get; set; } = "";
    public int SavedAssignments { get; set; }
    public int AlreadyAssigned { get; set; }
    public int RemainingAssignments { get; set; }
    public int RemainingRemovals { get; set; }
    public List<HousingRoomRecoveryLine> RoomChanges { get; set; } = [];
    public int HistoricalAssignmentsToClear { get; set; }
    public string Failure { get; set; } = "";
    public string Mode { get; set; } = "commuter";
    public string RateRevision { get; set; } = "";
    public List<HousingBillingRecoveryLine> BillingChanges { get; set; } = [];
}

public class RecoverHousingDraftInput
{
    public int PeriodId { get; set; }
    public Guid RunId { get; set; }
    public string Revision { get; set; } = "";
    public string RecoveryRevision { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Mode { get; set; } = "commuter";
    public string RateRevision { get; set; } = "";
    public bool Confirmed { get; set; }
}

public class HousingTermCopyPreview
{
    public int SourcePeriodId { get; set; }
    public int DestinationPeriodId { get; set; }
    public string SourcePeriodName { get; set; } = "";
    public string DestinationPeriodName { get; set; } = "";
    public int StudentsToCopy { get; set; }
    public int DestinationRooms { get; set; }
    public int IntentionalSinglesToReview { get; set; }
    public List<HousingTermCopyFeeAmount> FeesToCopy { get; set; } = [];
    public string FeeRevision { get; set; } = "";
    public string CopyRevision { get; set; } = "";
    public string Warning { get; set; } = "";
}

public class HousingTermCopyFeeAmount
{
    public string Building { get; set; } = "";
    public string RateChoice { get; set; } = "";
    public decimal BaseAmount { get; set; }
    public decimal SingleSurchargeAmount { get; set; }
}

public class CopyHousingTermInput
{
    public int SourcePeriodId { get; set; }
    public int DestinationPeriodId { get; set; }
    public int ExpectedStudents { get; set; }
    public string ExpectedFeeRevision { get; set; } = "";
    public string ExpectedCopyRevision { get; set; } = "";
    public bool Confirmed { get; set; }
}

public sealed record HousingBillingReview(int StudentUid, int TermCalendarId, decimal CurrentAmount,
    decimal ProposedAmount, string Revision);
public sealed record HousingBillingRecoveryLine(int StudentUid, string StudentName,
    decimal CurrentAmount, decimal ProposedAmount)
{
    public bool CurrentAmountVerified { get; init; } = true;
}

public sealed record HousingRoomRecoveryLine(int StudentUid,string StudentName,string CurrentRoom,string ProposedRoom);

public class HousingStudentSendResult
{
    public Guid RunId { get; set; }
    public int StudentUid { get; set; }
    public string? StudentName { get; set; }
    public string Status { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
    public ApplyHousingDraftInput Input { get; set; } = new();
}
