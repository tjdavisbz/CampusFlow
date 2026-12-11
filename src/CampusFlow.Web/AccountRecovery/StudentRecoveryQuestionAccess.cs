using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.AdvisorPortal;
using CampusFlow.Students;
using CampusFlow.StudentInformationSystems;
using CampusFlow.Web.Portals;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;

namespace CampusFlow.Web.AccountRecovery;

public sealed class StudentRecoveryQuestionAccess(ICurrentUser user, ICurrentTenant tenant,
    ICurrentStudentView view, IHttpContextAccessor http, IConfiguration config) : ITransientDependency
{
    public async Task<int?> OwnStudentUidAsync(CancellationToken ct = default, StudentProfile? currentProfile = null)
    {
        if (!config.GetValue<bool>("PasswordRecovery:Enabled") || user.Id is null || view.IsImpersonating ||
            !string.Equals(tenant.Name, "nelson", StringComparison.OrdinalIgnoreCase) ||
            !StudentOnlyAccountAccess.IsNelsonStudentMailbox(user.Email ?? "") ||
            http.HttpContext?.User.Claims.Any(x => x.Type == FacultyViewClaimTypes.FacultyId ||
                x.Type == SchedulerViewClaimTypes.Email || x.Type == StudentViewClaimTypes.ExternalStudentId) == true) return null;
        var student = currentProfile ?? await view.GetProfileAsync(ct);
        return student is { Provider: StudentInformationSystemProvider.ThesisElements } &&
            student.UserId == user.Id && student.TenantId == tenant.Id &&
            string.Equals(student.Email.Trim(), user.Email?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(student.ExternalStudentId, out var uid) && uid > 0 ? uid : null;
    }
}
