using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using CampusFlow.EntityFrameworkCore;
using CampusFlow.Localization;
using CampusFlow.MultiTenancy;
using CampusFlow.Permissions;
using CampusFlow.Web.Menus;
using CampusFlow.Web.Components.EnvironmentBanner;
using Volo.Abp.Ui.LayoutHooks;
using CampusFlow.Web.Administration;
using CampusFlow.Web.HealthChecks;
using CampusFlow.Web.BillApprovals;
using CampusFlow.Web.Payments;
using Microsoft.OpenApi;
using Volo.Abp;
using Volo.Abp.Studio;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.AspNetCore.Mvc.Localization;
using Volo.Abp.AspNetCore.Mvc.UI;
using Volo.Abp.AspNetCore.Mvc.UI.Bootstrap;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.Shared;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite.Bundling;
using Volo.Abp.Autofac;
using Volo.Abp.Mapperly;
using Volo.Abp.Modularity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.PermissionManagement.Web;
using Volo.Abp.UI.Navigation.Urls;
using Volo.Abp.UI;
using Volo.Abp.UI.Navigation;
using Volo.Abp.VirtualFileSystem;
using Volo.Abp.Identity.Web;
using Volo.Abp.FeatureManagement;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using Volo.Abp.TenantManagement.Web;
using System;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Validators;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Volo.Abp.Account.Web;
using Volo.Abp.AspNetCore.Mvc.UI.Bundling;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.Shared.Toolbars;
using Volo.Abp.AspNetCore.Serilog;
using Volo.Abp.Identity;
using Volo.Abp.Swashbuckle;
using Volo.Abp.OpenIddict;
using Volo.Abp.Security.Claims;
using Volo.Abp.SettingManagement.Web;
using Volo.Abp.Studio.Client.AspNetCore;
using CampusFlow.Web.Portals;
using CampusFlow.Branding;
using CampusFlow.Web.Branding;
using CampusFlow.Web.Observability;
using CampusFlow.Web.Maintenance;
using CampusFlow.Students;
using CampusFlow.Bibliu;
using Volo.Abp.Authorization.Permissions;

namespace CampusFlow.Web;

[DependsOn(
    typeof(CampusFlowHttpApiModule),
    typeof(CampusFlowApplicationModule),
    typeof(CampusFlowEntityFrameworkCoreModule),
    typeof(AbpAutofacModule),
    typeof(AbpStudioClientAspNetCoreModule),
    typeof(AbpIdentityWebModule),
    typeof(AbpAspNetCoreMvcUiLeptonXLiteThemeModule),
    typeof(AbpAccountWebOpenIddictModule),
    typeof(AbpTenantManagementWebModule),
    typeof(AbpFeatureManagementWebModule),
    typeof(AbpSwashbuckleModule),
    typeof(AbpAspNetCoreSerilogModule)
)]
public class CampusFlowWebModule : AbpModule
{
    public override void PreConfigureServices(ServiceConfigurationContext context)
    {
        var hostingEnvironment = context.Services.GetHostingEnvironment();
        var configuration = context.Services.GetConfiguration();
        ElementsEnvironmentGuard.Validate(configuration);

        context.Services.PreConfigure<AbpMvcDataAnnotationsLocalizationOptions>(options =>
        {
            options.AddAssemblyResource(
                typeof(CampusFlowResource),
                typeof(CampusFlowDomainModule).Assembly,
                typeof(CampusFlowDomainSharedModule).Assembly,
                typeof(CampusFlowApplicationModule).Assembly,
                typeof(CampusFlowApplicationContractsModule).Assembly,
                typeof(CampusFlowWebModule).Assembly
            );
        });

        PreConfigure<OpenIddictBuilder>(builder =>
        {
            builder.AddValidation(options =>
            {
                options.AddAudiences("CampusFlow");
                options.UseLocalServer();
                options.UseAspNetCore();
            });
        });

        if (!hostingEnvironment.IsDevelopment())
        {
            PreConfigure<AbpOpenIddictAspNetCoreOptions>(options =>
            {
                options.AddDevelopmentEncryptionAndSigningCertificate = false;
            });

            PreConfigure<OpenIddictServerBuilder>(serverBuilder =>
            {
                serverBuilder.AddProductionEncryptionAndSigningCertificate("openiddict.pfx", configuration["AuthServer:CertificatePassPhrase"]!);
                serverBuilder.SetIssuer(new Uri(configuration["AuthServer:Authority"]!));
            });
        }
    }

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.AddHostedService<CampusFlow.Web.CostTypes.CostTypeAutomationWorker>();
        context.Services.AddHostedService<CampusFlow.Web.ClearanceResets.ClearanceResetWorker>();
        var hostingEnvironment = context.Services.GetHostingEnvironment();
        var configuration = context.Services.GetConfiguration();

        Configure<AbpPermissionOptions>(options =>
            options.ValueProviders.Add<BibliuClientPermissionValueProvider>());
        Configure<AbpOpenIddictClaimsPrincipalOptions>(options =>
            options.ClaimsPrincipalHandlers.Add<BibliuClientClaimsPrincipalHandler>());

        context.Services.AddTransient<ITenantThemeProvider, ConfigurationTenantThemeProvider>();
        context.Services.AddTransient<IBillApprovalPdfGenerator, MigraDocBillApprovalPdfGenerator>();
        context.Services.AddTransient<IBillApprovalCompletionOperations, BillApprovalCompletionOperations>();
        context.Services.AddTransient<IBillApprovalMailSender, AzureBillApprovalMailSender>();
        context.Services.AddTransient<ICurrentStudentView, CurrentStudentView>();
        context.Services.AddTransient<CampusFlow.AdvisorPortal.ICurrentSchedulerView, CurrentSchedulerView>();
        context.Services.AddTransient<CampusFlow.AccountRecovery.IAccountRecoveryWorkflow, CampusFlow.Web.AccountRecovery.AccountRecoveryWorkflow>();
        context.Services.AddHttpContextAccessor();
        context.Services.AddTransient<CampusFlow.Web.Students.IStudentTermSelection, CampusFlow.Web.Students.StudentTermSelection>();
        context.Services.Configure<PayflowOptions>(configuration.GetSection(PayflowOptions.SectionName));
        context.Services.AddHttpClient<IPayflowGateway, PayflowGateway>(client =>
            client.Timeout = TimeSpan.FromSeconds(30));
        context.Services.AddHttpContextAccessor();
        context.Services.Configure<MaintenanceModeOptions>(
            configuration.GetSection(MaintenanceModeOptions.SectionName));
        context.Services.Configure<PerformanceLoggingOptions>(
            configuration.GetSection(PerformanceLoggingOptions.SectionName));
        context.Services.AddSingleton<DependencyPerformanceListener>();
        context.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(provider =>
            provider.GetRequiredService<DependencyPerformanceListener>());

        if (!configuration.GetValue<bool>("App:DisablePII"))
        {
            Microsoft.IdentityModel.Logging.IdentityModelEventSource.ShowPII = true;
            Microsoft.IdentityModel.Logging.IdentityModelEventSource.LogCompleteSecurityArtifact = true;
        }

        if (!configuration.GetValue<bool>("AuthServer:RequireHttpsMetadata"))
        {
            Configure<OpenIddictServerAspNetCoreOptions>(options =>
            {
                options.DisableTransportSecurityRequirement = true;
            });
            
            Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            });
        }

        if (CampusFlow.Web.AccountRecovery.RecoveryClientAddress.RequiresTrustedProxy(configuration) &&
            CampusFlow.Web.AccountRecovery.RecoveryClientAddress.HasConfiguration(configuration))
        {
            Configure<ForwardedHeadersOptions>(options =>
                CampusFlow.Web.AccountRecovery.RecoveryClientAddress.ConfigureForwarding(options, configuration));
        }

        if (hostingEnvironment.IsDevelopment())
        {
            context.Services.AddRazorPages()
                .AddRazorRuntimeCompilation();
        }

        ConfigureStudio(hostingEnvironment);
        ConfigureBundles(hostingEnvironment);
        Configure<AbpLayoutHookOptions>(options =>
            options.Add(LayoutHooks.Body.First, typeof(EnvironmentBannerViewComponent)));
        ConfigureUrls(configuration);
        ConfigureHealthChecks(context);
        ConfigureAuthentication(context);
        ConfigureMicrosoftIdentity(context, configuration);
        context.Services.ConfigureApplicationCookie(options =>
        {
            options.LoginPath = "/Account/MicrosoftLogin";
        });
        ConfigureVirtualFileSystem(hostingEnvironment);
        ConfigureNavigationServices();
        ConfigureAutoApiControllers();
        ConfigureSwaggerServices(context.Services);

        Configure<PermissionManagementOptions>(options =>
        {
            options.IsDynamicPermissionStoreEnabled = true;
        });
    }


    private void ConfigureHealthChecks(ServiceConfigurationContext context)
    {
        context.Services.AddCampusFlowHealthChecks();
    }

    private void ConfigureStudio(IHostEnvironment hostingEnvironment)
    {
        if (hostingEnvironment.IsProduction())
        {
            Configure<AbpStudioClientOptions>(options =>
            {
                options.IsLinkEnabled = false;
            });
        }
    }

    private void ConfigureBundles(IHostEnvironment hostingEnvironment)
    {
        Configure<AbpBundlingOptions>(options =>
        {
            options.StyleBundles.Configure(
                LeptonXLiteThemeBundles.Styles.Global,
                bundle =>
                {
                    bundle.AddFiles("/global-styles.css");
                }
            );

            options.ScriptBundles.Configure(
                LeptonXLiteThemeBundles.Scripts.Global,
                bundle =>
                {
                    bundle.AddFiles("/global-scripts.js");
                    bundle.AddFiles("/staff-student-user-editor.js");
                    if (hostingEnvironment.IsDevelopment())
                    {
                        bundle.AddFiles("/dev-login-helper.js");
                    }
                }
            );
        });
    }

    private void ConfigureUrls(IConfiguration configuration)
    {
        Configure<AppUrlOptions>(options =>
        {
            options.Applications["MVC"].RootUrl = configuration["App:SelfUrl"];
        });
    }

    private void ConfigureAuthentication(ServiceConfigurationContext context)
    {
        context.Services.ForwardIdentityAuthenticationForBearer(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        context.Services.Configure<AbpClaimsPrincipalFactoryOptions>(options =>
        {
            options.IsDynamicClaimsEnabled = true;
        });
    }

    private static void ConfigureMicrosoftIdentity(
        ServiceConfigurationContext context,
        IConfiguration configuration)
    {
        var authorityTenant = configuration["MicrosoftIdentity:AuthorityTenant"];
        var clientId = configuration["MicrosoftIdentity:ClientId"];
        var clientSecret = configuration["MicrosoftIdentity:ClientSecret"];

        if (string.IsNullOrWhiteSpace(authorityTenant) ||
            string.IsNullOrWhiteSpace(clientId) ||
            string.IsNullOrWhiteSpace(clientSecret))
        {
            return;
        }

        context.Services
            .AddAuthentication()
            .AddOpenIdConnect("MicrosoftEntra", "Sign in with Microsoft", options =>
            {
                options.SignInScheme = IdentityConstants.ExternalScheme;
                options.Authority = $"https://login.microsoftonline.com/{authorityTenant}/v2.0";
                options.ClientId = clientId;
                options.ClientSecret = clientSecret;
                options.CallbackPath = configuration["MicrosoftIdentity:CallbackPath"] ?? "/signin-oidc";
                options.SignedOutCallbackPath = configuration["MicrosoftIdentity:SignedOutCallbackPath"] ?? "/signout-callback-oidc";
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.SaveTokens = true;
                options.GetClaimsFromUserInfoEndpoint = false;
                options.Scope.Add("email");
                options.TokenValidationParameters.ValidateIssuer = true;
                options.TokenValidationParameters.IssuerValidator =
                    AadIssuerValidator.GetAadIssuerValidator(options.Authority).Validate;
                options.Events = new OpenIdConnectEvents
                {
                    OnTokenValidated = context =>
                    {
                        if (context.Principal?.Identity is not ClaimsIdentity identity)
                        {
                            return Task.CompletedTask;
                        }

                        var tenantId = context.Principal.FindFirstValue("tid") ??
                                       context.Principal.FindFirstValue(
                                           "http://schemas.microsoft.com/identity/claims/tenantid");
                        var objectId = context.Principal.FindFirstValue("oid") ??
                                      context.Principal.FindFirstValue(
                                          "http://schemas.microsoft.com/identity/claims/objectidentifier");
                        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(objectId))
                        {
                            context.Fail("The Microsoft identity is missing its tenant or object identifier.");
                            return Task.CompletedTask;
                        }

                        var existingIdentifier = identity.FindFirst(ClaimTypes.NameIdentifier);
                        if (existingIdentifier is not null)
                        {
                            identity.RemoveClaim(existingIdentifier);
                        }

                        identity.AddClaim(new Claim(
                            ClaimTypes.NameIdentifier,
                            $"{tenantId}:{objectId}"));

                        return Task.CompletedTask;
                    }
                };
            });
    }

    private void ConfigureVirtualFileSystem(IWebHostEnvironment hostingEnvironment)
    {
        Configure<AbpVirtualFileSystemOptions>(options =>
        {
            options.FileSets.AddEmbedded<CampusFlowWebModule>();

            if (hostingEnvironment.IsDevelopment())
            {
                options.FileSets.ReplaceEmbeddedByPhysical<CampusFlowDomainSharedModule>(Path.Combine(hostingEnvironment.ContentRootPath, string.Format("..{0}CampusFlow.Domain.Shared", Path.DirectorySeparatorChar)));
                options.FileSets.ReplaceEmbeddedByPhysical<CampusFlowDomainModule>(Path.Combine(hostingEnvironment.ContentRootPath, string.Format("..{0}CampusFlow.Domain", Path.DirectorySeparatorChar)));
                options.FileSets.ReplaceEmbeddedByPhysical<CampusFlowApplicationContractsModule>(Path.Combine(hostingEnvironment.ContentRootPath, string.Format("..{0}CampusFlow.Application.Contracts", Path.DirectorySeparatorChar)));
                options.FileSets.ReplaceEmbeddedByPhysical<CampusFlowApplicationModule>(Path.Combine(hostingEnvironment.ContentRootPath, string.Format("..{0}CampusFlow.Application", Path.DirectorySeparatorChar)));
                options.FileSets.ReplaceEmbeddedByPhysical<CampusFlowHttpApiModule>(Path.Combine(hostingEnvironment.ContentRootPath, string.Format("..{0}..{0}src{0}CampusFlow.HttpApi", Path.DirectorySeparatorChar)));
                options.FileSets.ReplaceEmbeddedByPhysical<CampusFlowWebModule>(hostingEnvironment.ContentRootPath);
            }
        });
    }

    private void ConfigureNavigationServices()
    {
        Configure<AbpNavigationOptions>(options =>
        {
            options.MenuContributors.Add(new CampusFlowMenuContributor());
        });

        Configure<AbpToolbarOptions>(options =>
        {
            options.Contributors.Add(new CampusFlowToolbarContributor());
        });
    }

    private void ConfigureAutoApiControllers()
    {
        Configure<AbpAspNetCoreMvcOptions>(options =>
        {
            options.ConventionalControllers.Create(typeof(CampusFlowApplicationModule).Assembly);
        });
    }

    private void ConfigureSwaggerServices(IServiceCollection services)
    {
        services.AddAbpSwaggerGen(
            options =>
            {
                options.SwaggerDoc("v1", new OpenApiInfo { Title = "CampusFlow API", Version = "v1" });
                options.DocInclusionPredicate((docName, description) => true);
                options.CustomSchemaIds(type => type.FullName);
            }
        );
    }

    public override void OnApplicationInitialization(ApplicationInitializationContext context)
    {
        var app = context.GetApplicationBuilder();
        var env = context.GetEnvironment();

        var recoveryProxyObserved = 0;
        app.Use(async (http, next) =>
        {
            // Record the internal ingress once for recovery readiness. Never log
            // a public client address, submitted details, or forwarded headers.
            if (Microsoft.AspNetCore.Http.HttpMethods.IsGet(http.Request.Method) &&
                http.Request.Path.Equals("/Account/PasswordReset", StringComparison.OrdinalIgnoreCase) &&
                CampusFlow.Web.AccountRecovery.RecoveryClientAddress.LinkLocalPeer(http) is string peer &&
                System.Threading.Interlocked.Exchange(ref recoveryProxyObserved, 1) == 0)
                app.ApplicationServices.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
                    .CreateLogger("CampusFlow.AccountRecovery.ProxyReadiness")
                    .LogInformation("Recovery ingress proxy observed: {ProxyAddress}", peer);
            await next();
        });
        app.UseForwardedHeaders();

        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }

        app.UseAbpRequestLocalization();

        if (!env.IsDevelopment())
        {
            app.UseErrorPage();
            app.UseHsts();
        }

        app.UseCorrelationId();
        app.UseMiddleware<LegacyPortalHomeRedirectMiddleware>();
        app.UseRouting();
        app.UseMiddleware<MaintenanceModeMiddleware>();
        app.Use(async (httpContext, next) =>
        {
            var isLegacyLoginPage = httpContext.Request.Path.Equals(
                "/Account/Login",
                StringComparison.OrdinalIgnoreCase);
            var isMicrosoftCallback = string.Equals(
                httpContext.Request.Query["handler"],
                "ExternalLoginCallback",
                StringComparison.OrdinalIgnoreCase);

            if (isLegacyLoginPage && !isMicrosoftCallback)
            {
                var destination = new QueryString();
                if (httpContext.Request.Query.TryGetValue("returnUrl", out var returnUrl) &&
                    !StringValues.IsNullOrEmpty(returnUrl))
                {
                    destination = destination.Add("returnUrl", returnUrl.ToString());
                }
                if (httpContext.Request.Query.TryGetValue("returnUrlHash", out var returnUrlHash) &&
                    !StringValues.IsNullOrEmpty(returnUrlHash))
                {
                    destination = destination.Add("returnUrlHash", returnUrlHash.ToString());
                }

                httpContext.Response.Redirect("/Account/MicrosoftLogin" + destination);
                return;
            }

            await next();
        });
        app.UseMiddleware<RequestPerformanceMiddleware>();
        app.MapAbpStaticAssets();
        app.UseAbpStudioLink();
        app.UseAbpSecurityHeaders();
        app.UseAuthentication();
        app.UseAbpOpenIddictValidation();

        app.UseMiddleware<DevelopmentPortalContextMiddleware>();

        if (MultiTenancyConsts.IsEnabled)
        {
            app.UseMultiTenancy();
        }

        app.UseUnitOfWork();
        app.UseMiddleware<ConfiguredAdministratorMiddleware>();
        app.UseDynamicClaims();
        app.UseMiddleware<StudentOnlyPortalMiddleware>();
        app.UseAuthorization();
        app.UseMiddleware<StudentViewContextMiddleware>();
        app.UseMiddleware<FacultyViewContextMiddleware>();
        app.UseMiddleware<SchedulerViewContextMiddleware>();
        app.UseSwagger();
        app.UseAbpSwaggerUI(options =>
        {
            options.SwaggerEndpoint("/swagger/v1/swagger.json", "CampusFlow API");
        });
        app.UseAuditing();
        app.UseAbpSerilogEnrichers();
        app.UseConfiguredEndpoints();
    }
}
