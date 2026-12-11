using System;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using CampusFlow.AdvisorPortal;
using CampusFlow.Housing;
using CampusFlow.Localization;
using CampusFlow.Students;
using CampusFlow.StudentInformationSystems;
using CampusFlow.Web.Menus;
using CampusFlow.Web.Portals;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.UI.Navigation;
using Volo.Abp.Users;
using Xunit;

namespace CampusFlow.Portals;

public sealed class StudentMenuVisibilityTests
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Housing_is_visible_without_eligibility_lookup_and_staff_sections_are_absent_in_student_view(bool impersonating)
    {
        var services=new ServiceCollection();var user=Substitute.For<ICurrentUser>();var view=Substitute.For<ICurrentStudentView>();
        var tenant=Substitute.For<ICurrentTenant>();var tenantId=Guid.NewGuid();var userId=Guid.NewGuid();
        tenant.Id.Returns(tenantId);tenant.Name.Returns("nelson");user.IsAuthenticated.Returns(true);user.Id.Returns(userId);
        user.Email.Returns(impersonating?"synthetic-staff@nelson.edu":"synthetic@my.nelson.edu");view.IsImpersonating.Returns(impersonating);
        view.GetProfileAsync(default).ReturnsForAnyArgs(new StudentProfile(Guid.NewGuid(),tenantId,userId,
            new(StudentInformationSystemProvider.ThesisElements,"42","100","synthetic@my.nelson.edu","Synthetic",null,"Student")));
        var config=new ConfigurationBuilder().AddInMemoryCollection(new System.Collections.Generic.Dictionary<string,string?>{{"PasswordRecovery:Enabled","True"}}).Build();var faculty=new FacultyPortalReader(config);
        var access=new StudentOnlyAccountAccess(user,new HttpContextAccessor(),Substitute.For<IRepository<StudentProfile,Guid>>(),[],faculty,NullLogger<StudentOnlyAccountAccess>.Instance);
        var permissions=Substitute.For<IPermissionChecker>();permissions.IsGrantedAsync(Arg.Any<string>()).Returns(true);
        var localizer=Substitute.For<IStringLocalizer<CampusFlowResource>>();
        localizer[Arg.Any<string>()].Returns(x=>new LocalizedString(x.Arg<string>(),x.Arg<string>()));
        var factory=Substitute.For<IStringLocalizerFactory>();factory.Create(Arg.Any<Type>()).Returns(localizer);
        var authorization=Substitute.For<IAbpAuthorizationService>();
        authorization.AuthorizeAsync(Arg.Any<ClaimsPrincipal>(),Arg.Any<object?>(),Arg.Any<string>()).Returns(AuthorizationResult.Success());
        services.AddSingleton<IAuthorizationService>(authorization);
        var mealPlans=Substitute.For<IMealPlanAppService>();
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
        services.AddSingleton(user);services.AddSingleton(view);services.AddSingleton(tenant);services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(faculty);services.AddSingleton(new FacultyAdvisingReader(config));services.AddSingleton(access);
        services.AddSingleton(permissions);services.AddSingleton<IStringLocalizerFactory>(factory);services.AddSingleton(localizer);
        services.AddSingleton<ILogger<CampusFlowMenuContributor>>(NullLogger<CampusFlowMenuContributor>.Instance);services.AddSingleton(mealPlans);
        services.AddTransient<IAbpLazyServiceProvider>(sp=>new AbpLazyServiceProvider(sp));
        using var provider=services.BuildServiceProvider();var menu=new ApplicationMenu(StandardMenus.Main,"Main");
        var context=new MenuConfigurationContext(menu,provider);
        await new CampusFlowMenuContributor().ConfigureMenuAsync(context);
        var student=Assert.Single(menu.Items,x=>x.Name==CampusFlowMenus.Student);
        Assert.Contains(student.Items,x=>x.Name==CampusFlowMenus.Housing&&x.DisplayName=="Housing & Meal Plan");
        Assert.Equal(!impersonating,student.Items.Any(x=>x.Name=="Student.SecurityQuestion"));
        await mealPlans.DidNotReceiveWithAnyArgs().GetAsync(default!);
        Assert.DoesNotContain(menu.Items,x=>x.Name==CampusFlowMenus.Admin||x.Name=="CampusFlow.Faculty"||
            x.Name=="Abp.Application.Main.Administration"||x.Name.Contains("Advisor")||x.Name.Contains("Scheduler"));
    }
}
