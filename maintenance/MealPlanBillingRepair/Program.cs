using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CampusFlow;
using CampusFlow.EntityFrameworkCore;
using CampusFlow.MealPlanTaxes;
using CampusFlow.Housing;
using CampusFlow.StudentInformationSystems;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Volo.Abp;
using Volo.Abp.Autofac;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Modularity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

var emptyHeaders=args.Length>=3 && args[2]=="empty-native-batches";
var term=0;
if(args.Length is <3 or >5 || args[0] is not("nonprod" or "production") || args[1] is not("preview" or "apply") ||
   !emptyHeaders && (!int.TryParse(args[2],out term) || term<=0) || args[1]=="apply" && args.Length is not (4 or 5) ||
   emptyHeaders && args.Length!=(args[1]=="apply"?4:3))
    throw new ArgumentException("Usage: MealPlanBillingRepair <nonprod|production> <preview|apply> <term-id> [reviewed-preview-sha256]");
var env=args[0];var apply=args[1]=="apply";
var studentFilter=emptyHeaders?null:apply?(args.Length==5?args[4]:null):(args.Length==4?args[3]:null);
if(studentFilter is not null && (studentFilter.Length>20 || !studentFilter.All(char.IsAsciiDigit)))throw new ArgumentException("Use a numeric student ID");
var root=Environment.GetEnvironmentVariable("CF_REPAIR_APP_ROOT")??"/home/site/wwwroot";
var cfg=new ConfigurationBuilder().AddJsonFile(Path.Combine(root,"appsettings.json"),true)
    .AddJsonFile(Path.Combine(root,"appsettings.Production.json"),true).AddEnvironmentVariables("APPSETTING_").AddEnvironmentVariables().Build();
cfg["ConnectionStrings:Default"]??=Environment.GetEnvironmentVariable("POSTGRESQLCONNSTR_Default");
var pg=new NpgsqlConnectionStringBuilder(cfg.GetConnectionString("Default"));
if(pg.Host!="psql-campusflow-prod-001.postgres.database.azure.com" || pg.Database!=(env=="production"?"postgres":"campusflow_nonprod") ||
   (env=="nonprod")!=(cfg["App:EnvironmentLabel"]=="NON-PRODUCTION")) throw new InvalidOperationException("Environment mismatch");
using var application=await AbpApplicationFactory.CreateAsync<MealRepairModule>(options=>
{
    options.Services.ReplaceConfiguration(cfg);
    options.Services.AddLogging();options.Services.AddMemoryCache();options.UseAutofac();
});
await application.InitializeAsync();var provider=application.ServiceProvider;
using var scope=provider.CreateScope();var currentTenant=scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
var tenant=Guid.Parse(cfg["PasswordRecovery:CampusFlowTenantId"]??throw new InvalidOperationException("Tenant configuration missing"));
using var university=currentTenant.Change(tenant,"nelson");
if(emptyHeaders)
{
    // Run this maintenance mode only while staff housing/meal changes are paused.
    // No populated header, even a zero-dollar one, is eligible for deletion.
    using var http=new HttpClient();
    var cleanup=new ElementsEmptyBatchCleanup(cfg,provider.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
        scope.ServiceProvider.GetRequiredService<IElementsHousingAssignmentWriter>(),http);
    var preview=await cleanup.PreviewAsync();
    var removed=apply?await cleanup.ApplyAsync(args[3]):0;
    Console.WriteLine(JsonSerializer.Serialize(new{environment=env,mode=args[1],scope="empty-native-batches",previewSha256=preview.Revision,
        emptyHeaders=preview.Headers.Count,removed,applied=apply,assignmentChanges=false,paymentsSubmitted=false,billsApproved=false}));
    await application.ShutdownAsync();return;
}
var assignments=scope.ServiceProvider.GetRequiredService<IStudentInformationSystemMealPlanRemovalService>();
var batches=scope.ServiceProvider.GetRequiredService<IElementsMealPlanBatchService>();
var tax=scope.ServiceProvider.GetRequiredService<IMealPlanTaxCoordinator>();
var read=scope.ServiceProvider.GetRequiredService<IElementsMealPlanBatchReadModel>();
var taxRead=scope.ServiceProvider.GetRequiredService<IElementsMealPlanTaxReadModel>();
// Exercise the durable store's real provider before any external write. The
// maintenance host needs the same property injection as the portal's EF store.
using(var preflight=scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew:true,isTransactional:false))
    await scope.ServiceProvider.GetRequiredService<IRepository<MealPlanTaxCharge,Guid>>().GetCountAsync();
var destination=await taxRead.DestinationAsync(requireOpenBatch:false);
var discovered=new List<(int Student,StudentMealPlanAssignment Assignment)>();
await using(var db=new SqlConnection(cfg.GetConnectionString("ThesisElementsReadOnly")))
{
    await db.OpenAsync();await using var query=new SqlCommand("SELECT a.StudentUID,a.AssignmentID,p.MealPlanID,p.MealPlanName,p.Amount FROM StudentLife.MealPlanStudentAssignments a JOIN StudentLife.MealPlans p ON p.MealPlanID=a.MealPlanID WHERE p.TermCalendarID=@Term AND (@StudentId IS NULL OR a.StudentUID=(SELECT StudentUID FROM dbo.Student WHERE StudentID=@StudentId)) ORDER BY a.StudentUID",db);
    query.Parameters.AddWithValue("@Term",term);query.Parameters.Add("@StudentId",System.Data.SqlDbType.VarChar,20).Value=(object?)studentFilter??DBNull.Value;await using var rows=await query.ExecuteReaderAsync();while(await rows.ReadAsync())discovered.Add((rows.GetInt32(0),new(rows.GetInt32(1),rows.GetInt32(2),term,rows.GetString(3),rows.IsDBNull(4)?null:Convert.ToDecimal(rows.GetValue(4)))));
}
var evidence=new List<object>();var work=new List<(int Student,int Plan,bool MissingTax)>();var paid=0;var zero=0;var moves=0;var missingTaxes=0;var zeroEntries=0;
var students=discovered.Select(x=>x.Student).Distinct().ToArray();
foreach(var student in students)
{
    // Preview is read-only reporting. Apply rechecks this exact assignment live.
    var rows=discovered.Where(x=>x.Student==student).Select(x=>x.Assignment).ToArray();
    if(rows.Length!=1)throw new InvalidOperationException("A student has multiple meal assignments; resolve that case before this repair.");
    var row=rows[0];if(row.Amount is not decimal amount || amount<0)throw new InvalidOperationException("An assigned price is unavailable");
    if(amount==0)
    {
        zero++;
        await using var db=new SqlConnection(cfg.GetConnectionString("ThesisElementsReadOnly"));await db.OpenAsync();
        await using var query=new SqlCommand("""
            SELECT b.BillingBatchID,b.BatchMasterID,p.TransDocID
            FROM StudentLife.MealPlanStudentAssignments a
            JOIN StudentLife.MealPlans p ON p.MealPlanID=a.MealPlanID
            JOIN dbo.BillingBatch b ON b.OwnerUID=a.StudentUID AND b.TermCalendarID=p.TermCalendarID AND b.TransDocID=p.TransDocID
            JOIN dbo.BatchMaster m ON m.BatchMasterID=b.BatchMasterID
            WHERE a.StudentUID=@Student AND a.AssignmentID=@Assignment AND p.MealPlanID=@Plan
              AND p.TermCalendarID=@Term AND p.Amount=0
              AND COALESCE(b.Debits,0)=0 AND COALESCE(b.Credits,0)=0 AND COALESCE(b.ARTypeID,0)=0
              AND COALESCE(b.RefNo,'')='' AND LTRIM(RTRIM(b.Description))='Meal Plan'
              AND m.Comment='Meal Plan Charges' AND m.Status='Open' AND m.SourceModuleID IN (2,15)
            ORDER BY b.BillingBatchID;
            """,db){CommandTimeout=20};
        query.Parameters.AddWithValue("@Student",student);query.Parameters.AddWithValue("@Assignment",row.AssignmentId);
        query.Parameters.AddWithValue("@Plan",row.MealPlanId);query.Parameters.AddWithValue("@Term",term);
        var entries=new List<object>();await using var reader=await query.ExecuteReaderAsync();
        while(await reader.ReadAsync())entries.Add(new{entry=reader.GetInt32(0),batch=reader.GetInt32(1),document=reader.GetInt32(2)});
        zeroEntries+=entries.Count;if(entries.Count>0)work.Add((student,row.MealPlanId,false));
        evidence.Add(new{student,row.AssignmentId,row.MealPlanId,amount,entries});continue;
    }
    paid++;var target=new MealPlanTaxTarget(student,term,row.AssignmentId,row.MealPlanId,amount);
    var snapshot=await read.ReadAsync(target,destination,CancellationToken.None);
    var priorTax=snapshot.Entries.SingleOrDefault(x=>x.Kind=="sales tax");
    var reported=await taxRead.ReadAsync(target,priorTax is null?destination:destination with{BatchId=priorTax.BatchId},CancellationToken.None);
    var studentMoves=snapshot.Entries.Count(x=>x.BatchId!=destination.BatchId);moves+=studentMoves;
    var missingTax=reported.PostedId is null && reported.BatchId is null;
    if(missingTax)missingTaxes++;
    if(studentMoves>0||missingTax)work.Add((student,row.MealPlanId,missingTax));
    evidence.Add(new{target,snapshot,reported});
}
var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{env,term,studentFilter,destination,evidence})))).ToLowerInvariant();
if(apply)
{
    if(args[3]!=hash)throw new InvalidOperationException("The reviewed assignments or charges changed; generate a new preview");
    var completed=0;
    foreach(var row in work)
    {
        // Existing assignments remain intact. This reconciles the same pending
        // charge IDs, cleans exact zero entries and records tax through its normal
        // durable one-send coordinator. No approval or payment is submitted.
        await batches.AfterAssignmentAsync(row.Student,row.Plan);
        if(row.MissingTax)await tax.EnsureForSelectionAsync(row.Student.ToString(),term.ToString());
        Console.WriteLine(JsonSerializer.Serialize(new{eventType="repair-progress",completed=++completed,total=work.Count}));
    }
}
Console.WriteLine(JsonSerializer.Serialize(new{environment=env,mode=args[1],termId=term,previewSha256=hash,
    studentCount=students.Length,paidPlans=paid,zeroPricePlans=zero,zeroDollarEntries=zeroEntries,pendingChargeMoves=moves,missingTaxCount=missingTaxes,
    affectedStudents=work.Count,taxAttemptStoreReadable=true,applied=apply,assignmentChanges=false,paymentsSubmitted=false,billsApproved=false}));
await application.ShutdownAsync();

[DependsOn(typeof(AbpAutofacModule),typeof(CampusFlowApplicationModule),typeof(CampusFlowEntityFrameworkCoreModule))]
public sealed class MealRepairModule:AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        Configure<AbpBackgroundJobOptions>(options=>options.IsJobExecutionEnabled=false);
        Configure<AbpBackgroundWorkerOptions>(options=>options.IsEnabled=false);
    }
}
