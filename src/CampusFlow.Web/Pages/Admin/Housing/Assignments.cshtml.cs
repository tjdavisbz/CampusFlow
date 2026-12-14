using System;
using System.Threading.Tasks;
using CampusFlow.Housing;
using CampusFlow.Permissions;
using Volo.Abp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using CampusFlow.Web.Housing;
using Volo.Abp.BackgroundJobs;

namespace CampusFlow.Web.Pages.Admin.Housing;

[Authorize(CampusFlowPermissions.Admin.HousingAssignments)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AssignmentsModel(IHousingWorkspaceAppService workspace, IConfiguration configuration,
    IHousingRecoveryDispatcher recovery,IBackgroundJobStore jobs) : CampusFlowPageModel
{
    public string EnvironmentName =>
        string.Equals(configuration["App:EnvironmentLabel"], "NON-PRODUCTION", StringComparison.OrdinalIgnoreCase)
            ? "NON-PRODUCTION" : "PRODUCTION";
    public bool CanApplyToElements =>
        (configuration.GetValue<bool>("Housing:EnableNonProductionWrites") &&
         string.Equals(configuration["App:EnvironmentLabel"], "NON-PRODUCTION", StringComparison.OrdinalIgnoreCase)) ||
        (configuration.GetValue<bool>("Housing:EnableProductionWrites") &&
         string.IsNullOrWhiteSpace(configuration["App:EnvironmentLabel"]));
    public void OnGet() { }
    public async Task<JsonResult> OnGetPeriodsAsync() => new(await workspace.GetPeriodsAsync());
    public async Task<JsonResult> OnGetSetupAsync(int periodId) => new(await workspace.GetPeriodSetupAsync(periodId));
    public async Task<JsonResult> OnGetDraftAsync(int periodId) => new(await workspace.GetAsync(periodId));
    public async Task<JsonResult> OnGetStudentsAsync(string query, int periodId) => new(await workspace.SearchStudentsAsync(query, periodId));
    public async Task<JsonResult> OnGetPreviewAsync(int periodId) => new(await workspace.PreviewAsync(periodId));
    public async Task<JsonResult> OnGetRateRevisionAsync(int periodId) => new(await workspace.GetRateRevisionAsync(periodId));
    public async Task<JsonResult> OnGetRecoveryAsync(int periodId)
    {
        try { return new(await workspace.PreviewRecoveryAsync(periodId)); }
        catch (UserFriendlyException error) { return new(new { error = new { message = error.Message } }) { StatusCode = 409 }; }
    }
    public async Task<JsonResult> OnPostResumeAsync([FromBody] RecoverHousingDraftInput input)
    {
        try { return new(await recovery.QueueAsync(input)); }
        catch (UserFriendlyException error) { return new(new { error = new { message = error.Message } }) { StatusCode = 409 }; }
    }
    public async Task<JsonResult> OnGetRecoveryStatusAsync(int periodId,string? jobId=null)
    {
        var pending=Guid.TryParse(jobId,out var id) && await jobs.FindAsync(id) is not null;
        return new(new { pending,state=await workspace.GetProgressAsync(periodId) });
    }
    public async Task<JsonResult> OnPostSaveAsync([FromBody] HousingWorkspaceState input) => new(await workspace.SaveAsync(input));
    public async Task<JsonResult> OnPostStudentPreviewAsync([FromBody] ApplyHousingDraftInput input) => new(await workspace.PreviewStudentAsync(input));
    public async Task<JsonResult> OnPostApplyAsync([FromBody] ApplyHousingDraftInput input)
    {
        try { return new(await recovery.QueueApplyAsync(input)); }
        catch (UserFriendlyException error)
        {
            return new(new { error = new { message = error.Message } }) { StatusCode = 409 };
        }
    }
    public async Task<JsonResult> OnPostRefreshAsync([FromBody] RefreshInput input)
    {
        if (!input.Confirmed) throw new InvalidOperationException("Confirm replacing the draft before refreshing.");
        return new(await workspace.RefreshAsync(input.PeriodId, input.Revision));
    }
    public class RefreshInput
    {
        public int PeriodId { get; set; }
        public string? Revision { get; set; }
        public bool Confirmed { get; set; }
    }
}
