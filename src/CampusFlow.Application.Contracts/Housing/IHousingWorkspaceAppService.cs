using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace CampusFlow.Housing;

public interface IHousingWorkspaceAppService : IApplicationService
{
    Task<List<HousingPeriodOption>> GetPeriodsAsync();
    Task<HousingPeriodSetup> GetPeriodSetupAsync(int periodId);
    Task<HousingWorkspaceState?> GetAsync(int periodId);
    Task<HousingWorkspaceState?> GetProgressAsync(int periodId);
    Task<HousingSingleSendPreview> PreviewStudentAsync(ApplyHousingDraftInput input);
    Task<HousingWorkspaceState> RefreshAsync(int periodId, string? revision);
    Task<HousingWorkspaceState> SaveAsync(HousingWorkspaceState input);
    Task<List<HousingWorkspaceChange>> PreviewAsync(int periodId);
    Task<string> GetRateRevisionAsync(int periodId);
    Task<HousingWorkspaceState> ApplyAssignmentsAsync(ApplyHousingDraftInput input);
    Task<HousingRecoveryPreview> PreviewRecoveryAsync(int periodId);
    Task<HousingWorkspaceState> ResumePartialAssignmentsAsync(RecoverHousingDraftInput input);
    Task<HousingWorkspaceState> ResumeBillingReconciliationAsync(RecoverHousingDraftInput input);
    Task<HousingWorkspaceState> ResumeCommuterAssignmentsAsync(RecoverHousingDraftInput input);
    Task<List<HousingStudentOption>> SearchStudentsAsync(string query, int periodId);
    Task<HousingTermCopyPreview> PreviewTermCopyAsync(int sourcePeriodId, int destinationPeriodId);
    Task<HousingWorkspaceState> CopyTermDraftAsync(CopyHousingTermInput input);
}
