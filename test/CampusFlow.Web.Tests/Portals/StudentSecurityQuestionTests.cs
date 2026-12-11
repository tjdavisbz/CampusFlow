using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using CampusFlow.AccountRecovery;
using CampusFlow.AdvisorPortal;
using CampusFlow.Students;
using CampusFlow.StudentInformationSystems;
using CampusFlow.Web.AccountRecovery;
using CampusFlow.Web.Pages.Account;
using CampusFlow.Web.Portals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Volo.Abp.Auditing;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Users;
using Xunit;

namespace CampusFlow.Portals;

public sealed class StudentSecurityQuestionTests
{
    private static (DefaultHttpContext Context, StudentRecoveryQuestionAccess Access, ICurrentStudentView View) Request(string? claim = null, string email = "synthetic@my.nelson.edu", bool own = true)
    {
        var userId = Guid.NewGuid(); var tenantId = Guid.NewGuid();
        var user = Substitute.For<ICurrentUser>(); user.Id.Returns(userId); user.Email.Returns(email);
        var tenant = Substitute.For<ICurrentTenant>(); tenant.Id.Returns(tenantId); tenant.Name.Returns("nelson");
        var context = new DefaultHttpContext(); context.Request.Scheme="https"; context.Request.Method="GET"; context.Request.Path="/Schedule";
        context.User=new ClaimsPrincipal(new ClaimsIdentity(claim is null?[]:[new Claim(claim,"test")],"test"));
        var view=Substitute.For<ICurrentStudentView>();
        view.IsImpersonating.Returns(claim==StudentViewClaimTypes.ExternalStudentId);
        view.GetProfileAsync(default).ReturnsForAnyArgs(new StudentProfile(Guid.NewGuid(),tenantId,own?userId:Guid.NewGuid(),
            new(StudentInformationSystemProvider.ThesisElements,"42","100",email,"Synthetic",null,"Student")));
        var configuration=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"PasswordRecovery:Enabled","true"}}).Build();
        return (context,new StudentRecoveryQuestionAccess(user,tenant,view,new HttpContextAccessor{HttpContext=context},configuration),view);
    }
    [Theory] [InlineData(StudentViewClaimTypes.ExternalStudentId)] [InlineData(FacultyViewClaimTypes.FacultyId)] [InlineData(SchedulerViewClaimTypes.Email)]
    public async Task No_impersonation_context_can_enroll_a_targets_question(string claim)
    {var r=Request(claim);Assert.Null(await r.Access.OwnStudentUidAsync());}
    [Theory] [InlineData("staff@nelson.edu",true)] [InlineData("synthetic@my.nelson.edu",false)]
    public async Task A_staff_link_or_different_profile_owner_is_not_question_authority(string email,bool own)
    {var r=Request(email:email,own:own);Assert.Null(await r.Access.OwnStudentUidAsync());}
    [Fact] public async Task First_student_page_prompts_only_when_question_absent_and_preserves_local_return_url()
    {
        var r=Request();var store=Substitute.For<IAccountRecoveryVerificationStore>();bool reached=false;
        await new StudentSecurityQuestionMiddleware(_=>{reached=true;return Task.CompletedTask;}).InvokeAsync(r.Context,r.Access,store,NullLogger<StudentSecurityQuestionMiddleware>.Instance);
        Assert.False(reached);Assert.Equal("/Account/SecurityQuestion?returnUrl=%2FSchedule",r.Context.Response.Headers.Location.ToString());
        store.GetAsync(42,default).ReturnsForAnyArgs(RecoveryVerification.Enroll(Guid.NewGuid(),Guid.NewGuid(),42,1000001,"Synthetic?","Synthetic answer"));
        await new StudentSecurityQuestionMiddleware(_=>{reached=true;return Task.CompletedTask;}).InvokeAsync(r.Context,r.Access,store,NullLogger<StudentSecurityQuestionMiddleware>.Instance);
        Assert.True(reached);
    }
    [Fact] public async Task Store_outage_does_not_lock_the_student_out_of_the_portal()
    {
        var r=Request();var store=Substitute.For<IAccountRecoveryVerificationStore>();store.GetAsync(42,default).ReturnsForAnyArgs(Task.FromException<RecoveryVerification?>(new InvalidOperationException("private detail")));bool reached=false;
        await new StudentSecurityQuestionMiddleware(_=>{reached=true;return Task.CompletedTask;}).InvokeAsync(r.Context,r.Access,store,NullLogger<StudentSecurityQuestionMiddleware>.Instance);
        Assert.True(reached);
    }
    [Theory] [InlineData("/Account/SecurityQuestion")] [InlineData("/Account/Logout")] [InlineData("/signin-oidc")] [InlineData("/Admin/Housing")] [InlineData("/api/app/meal-plan")] [InlineData("/css/site.css")]
    public void Security_setup_never_intercepts_callbacks_admin_posts_or_assets(string path)
    {Assert.False(StudentSecurityQuestionMiddleware.IsStudentPage(path));}
    [Fact] public async Task Saving_never_redisplays_answers_or_keeps_them_in_model_state()
    {
        var r=Request();var proofs=Substitute.For<IAccountRecoveryVerificationStore>();var store=Substitute.For<IAccountRecoveryQuestionStore>();
        store.SaveAsync(42,null,1000001,SecurityQuestionModel.Choices[1000001],"","Synthetic answer",default).Returns(true);
        var page=new SecurityQuestionModel(r.Access,proofs,store){PageContext=new PageContext{HttpContext=r.Context}};
        var input=new SecurityQuestionModel.QuestionInput{QuestionId=1000001,Answer="Synthetic answer",Confirmation="Synthetic answer"};page.Input=input;
        page.ModelState.AddModelError("Input.Answer","Synthetic answer");
        Assert.IsType<PageResult>(await page.OnPostAsync());Assert.True(page.Saved);Assert.Empty(page.ModelState);
        Assert.Empty(page.Input.Answer);Assert.Empty(page.Input.Confirmation);Assert.Empty(input.Answer);Assert.Empty(input.Confirmation);
        Assert.True(Attribute.IsDefined(typeof(SecurityQuestionModel),typeof(DisableAuditingAttribute)));
        Assert.True(Attribute.IsDefined(typeof(SecurityQuestionModel),typeof(AutoValidateAntiforgeryTokenAttribute)));
    }
}
