using System;
using System.Threading.Tasks;
using CampusFlow.AccountRecovery;
using CampusFlow.Web.AccountRecovery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CampusFlow.Web.Portals;

public sealed class StudentSecurityQuestionMiddleware(RequestDelegate next)
{
    public static bool IsStudentPage(PathString path) => path == "/" || path.StartsWithSegments("/Schedule") ||
        path.StartsWithSegments("/DegreeAudit") || path.StartsWithSegments("/Housing") ||
        path.StartsWithSegments("/FinancialAid") || path.StartsWithSegments("/Billing") || path.StartsWithSegments("/BillApproval") ||
        path.StartsWithSegments("/BillApprovalHistory") || path.StartsWithSegments("/CourseSelection") ||
        path.StartsWithSegments("/Documents") || path.StartsWithSegments("/ChapelAttendance") || path.StartsWithSegments("/PrivacyPasswords");
    public async Task InvokeAsync(HttpContext context, StudentRecoveryQuestionAccess access,
        IAccountRecoveryVerificationStore proofs, ILogger<StudentSecurityQuestionMiddleware> logger)
    {
        if (HttpMethods.IsGet(context.Request.Method) && context.User.Identity?.IsAuthenticated == true && IsStudentPage(context.Request.Path))
        {
            try
            {
                var uid = await access.OwnStudentUidAsync(context.RequestAborted);
                if (uid is not null)
                {
                    var proof = await proofs.GetAsync(uid.Value, context.RequestAborted);
                    if (proof is null || (!proof.IsBlocked && !proof.QuestionId.HasValue))
                    {
                        context.Response.Headers.CacheControl = "no-store";
                        context.Response.Redirect("/Account/SecurityQuestion?returnUrl=" + Uri.EscapeDataString(context.Request.Path + context.Request.QueryString));
                        return;
                    }
                }
            }
            catch (Exception e) when (!context.RequestAborted.IsCancellationRequested)
            {
                // A question-store outage must not lock students out of the portal.
                logger.LogWarning("Security-question prompt is unavailable ({FailureType}).", e.GetType().Name);
            }
        }
        await next(context);
    }
}
