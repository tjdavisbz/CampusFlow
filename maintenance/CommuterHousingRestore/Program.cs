using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CampusFlow.Housing;
using CampusFlow.StudentInformationSystems;
using Microsoft.Extensions.Configuration;
using Npgsql;

if(args.Length is < 3 or > 4 || args[0] is not ("nonprod" or "production") || args[1] is not ("preview" or "apply"))
    throw new ArgumentException("Usage: CommuterHousingRestore <nonprod|production> <preview|apply> <private-output-directory> [reviewed-preview-hash]");
var environment=args[0];var apply=args[1]=="apply";var output=Path.GetFullPath(args[2]);Directory.CreateDirectory(output);
if(apply&&args.Length!=4)throw new ArgumentException("Apply requires the reviewed preview hash.");
var cfg=new ConfigurationBuilder().AddJsonFile("/home/site/wwwroot/appsettings.json",true)
    .AddJsonFile("/home/site/wwwroot/appsettings.Production.json",true).AddEnvironmentVariables().Build();
var pg=new NpgsqlConnectionStringBuilder(cfg.GetConnectionString("Default")??Environment.GetEnvironmentVariable("POSTGRESQLCONNSTR_Default"));
if(pg.Host!="psql-campusflow-prod-001.postgres.database.azure.com" || pg.Database!=(environment=="production"?"postgres":"campusflow_nonprod") ||
    (environment=="nonprod")!=(cfg["App:EnvironmentLabel"]=="NON-PRODUCTION"))throw new InvalidOperationException("CampusFlow environment mismatch.");
var replica=cfg.GetConnectionString("ThesisElementsReadOnly")??"";
if(!replica.Contains(environment=="production"?"sql-elm-prod-usc-replica.database.windows.net":"sql-elm-nonprod-usc-replica.database.windows.net",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Elements environment mismatch.");
var sourceReader=new ElementsMigratedHousingReader(cfg);
var source=await sourceReader.ReadForTermAsync(269)??throw new InvalidOperationException("Spring 2027 is unavailable.");
var elements=new ElementsHousingReader(cfg,sourceReader);var live=await elements.GetRoomsAsync(source.PeriodId);
var targets=live.Where(r=>StudentHousingEligibility.IsCommuterBuilding(r.Building)).ToList();
var commuters=targets.SelectMany(r=>r.Occupants.Select(o=>(Room:r,Occupant:o))).ToDictionary(x=>x.Occupant.StudentUid);
if(commuters.Count==0)throw new InvalidOperationException("No Elements commuter assignments to restore.");
await using var db=new NpgsqlConnection(pg.ConnectionString);await db.OpenAsync();
await using var tx=await db.BeginTransactionAsync(IsolationLevel.Serializable);
await using(var settings=new NpgsqlCommand((apply?"":"SET TRANSACTION READ ONLY;")+"SET LOCAL lock_timeout='5s';SET LOCAL statement_timeout='45s';",db,tx))await settings.ExecuteNonQueryAsync();
Guid id,tenant;string baseline,desired,extra,stamp;DateTime refreshed;
await using(var read=new NpgsqlCommand("""
    SELECT d."Id",d."TenantId",d."BaselineJson",d."RoomsJson",d."ExtraProperties",d."ConcurrencyStamp",d."RefreshedAt"
    FROM "AppHousingAssignmentDrafts" d JOIN "AbpTenants" t ON t."Id"=d."TenantId"
    WHERE d."PeriodId"=@Period AND NOT d."IsDeleted" AND NOT t."IsDeleted" AND lower(t."Name")='nelson'
    """+(apply?" FOR UPDATE OF d":""),db,tx)){
    read.Parameters.AddWithValue("Period",source.PeriodId);await using var row=await read.ExecuteReaderAsync();
    if(!await row.ReadAsync())throw new InvalidOperationException("Existing workspace required.");
    id=row.GetGuid(0);tenant=row.GetGuid(1);baseline=row.GetString(2);desired=row.GetString(3);extra=row.GetString(4);stamp=row.GetString(5);refreshed=row.GetDateTime(6);
    if(await row.ReadAsync())throw new InvalidOperationException("Ambiguous workspace.");
}
var envelope=new HousingAssignmentDraft(id,tenant,source.PeriodId,baseline,refreshed);var properties=JsonNode.Parse(extra)!.AsObject();
foreach(var pair in properties)envelope.ExtraProperties[pair.Key]=pair.Value is null?null!:JsonSerializer.Deserialize<JsonElement>(pair.Value.ToJsonString());
HousingApplyProgress.EnsureEditable(envelope,DateTime.UtcNow);
if(HousingRecoveryDispatch.Read(envelope)?.IsActive(envelope,DateTime.UtcNow)==true)throw new InvalidOperationException("Housing work active.");
if(baseline!=desired)throw new InvalidOperationException("Staff have unapplied changes. Preserve and review them before restoring.");
const string marker="CF069CommuterCatalogRestoreV1";
if(properties.ContainsKey(marker))throw new InvalidOperationException("Restoration already recorded; inspect rather than repeat.");
var before=JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(baseline)!;
var after=JsonSerializer.Deserialize<List<HousingWorkspaceRoom>>(desired)!;
var unaffected=Capture(before.Where(r=>!StudentHousingEligibility.IsCommuterBuilding(r.Building)))
    .Where(x=>!commuters.ContainsKey(x.Key)).ToDictionary();
var beforeCommuters=before.Where(r=>StudentHousingEligibility.IsCommuterBuilding(r.Building)).Sum(r=>r.Occupants.Count);
foreach(var room in after)room.Occupants.RemoveAll(o=>commuters.ContainsKey(o.StudentUid));
foreach(var target in targets){
    var room=after.SingleOrDefault(r=>r.Id==target.Id);
    if(room is null||room.Building!=target.Building||room.Name!=target.Name)throw new InvalidOperationException("Workspace room catalog changed; review before restoring.");
    foreach(var occupant in target.Occupants){
        var prior=before.Where(r=>r.Id==room.Id).SelectMany(r=>r.Occupants).SingleOrDefault(o=>o.StudentUid==occupant.StudentUid);
        room.Occupants.Add(prior??occupant);
    }
}
var preserved=Capture(after);
if(unaffected.Any(x=>!preserved.TryGetValue(x.Key,out var value)||value!=x.Value))throw new InvalidOperationException("An unrelated residential assignment changed.");
if(after.SelectMany(r=>r.Occupants).GroupBy(o=>o.StudentUid).Any(g=>g.Count()!=1))throw new InvalidOperationException("Duplicate assignment in restoration.");
var next=JsonSerializer.Serialize(after);var preview=Hash(environment+id+stamp+baseline+desired+extra+JsonSerializer.Serialize(commuters.Keys.Order())+next);
var summary=new {environment,periodId=source.PeriodId,termCalendarId=269,previewSha256=preview,
    assignmentsBefore=before.Sum(r=>r.Occupants.Count),assignmentsAfter=after.Sum(r=>r.Occupants.Count),
    commutersBefore=beforeCommuters,commutersAfter=after.Where(r=>StudentHousingEligibility.IsCommuterBuilding(r.Building)).Sum(r=>r.Occupants.Count),
    recoveredHistoricalCommuters=source.RecoveredCommuters.Count,unrelatedResidentialAssignmentsPreserved=true,
    nativeCommuterAssignmentsPreserved=true,elementsAssignmentsOrBillingWritten=false};
if(apply){
    if(args[3]!=preview)throw new InvalidOperationException("Workspace or source changed since preview; no restoration applied.");
    Private(Path.Combine(output,"backup-"+preview+".json"),JsonSerializer.Serialize(new{id,tenant,baseline,desired,extra,stamp,refreshed}));
    properties[marker]=JsonSerializer.SerializeToNode(new{atUtc=DateTime.UtcNow,summary});var nextExtra=properties.ToJsonString();var nextStamp=Guid.NewGuid().ToString("N");
    await using(var update=new NpgsqlCommand("""
        UPDATE "AppHousingAssignmentDrafts" SET "BaselineJson"=@Next,"RoomsJson"=@Next,"ExtraProperties"=@Extra,
          "ConcurrencyStamp"=@NextStamp,"LastModificationTime"=@Now,"LastModifierId"=NULL
        WHERE "Id"=@Id AND "TenantId"=@Tenant AND "ConcurrencyStamp"=@Stamp AND NOT "IsDeleted"
          AND "BaselineJson"=@OldBaseline AND "RoomsJson"=@OldDesired AND "ExtraProperties"=@OldExtra
        """,db,tx)){
        update.Parameters.AddWithValue("Next",next);update.Parameters.AddWithValue("Extra",nextExtra);update.Parameters.AddWithValue("NextStamp",nextStamp);
        update.Parameters.AddWithValue("Now",DateTime.SpecifyKind(DateTime.UtcNow,DateTimeKind.Unspecified));update.Parameters.AddWithValue("Id",id);update.Parameters.AddWithValue("Tenant",tenant);
        update.Parameters.AddWithValue("Stamp",stamp);update.Parameters.AddWithValue("OldBaseline",baseline);update.Parameters.AddWithValue("OldDesired",desired);update.Parameters.AddWithValue("OldExtra",extra);
        if(await update.ExecuteNonQueryAsync()!=1)throw new InvalidOperationException("Workspace changed; restoration rolled back.");
    }
    await using(var verify=new NpgsqlCommand("SELECT \"BaselineJson\",\"RoomsJson\",\"ExtraProperties\" FROM \"AppHousingAssignmentDrafts\" WHERE \"Id\"=@Id",db,tx)){
        verify.Parameters.AddWithValue("Id",id);await using var row=await verify.ExecuteReaderAsync();
        if(!await row.ReadAsync()||row.GetString(0)!=next||row.GetString(1)!=next||row.GetString(2)!=nextExtra)throw new InvalidOperationException("Restoration readback failed.");
    }
    await tx.CommitAsync();
}else await tx.RollbackAsync();
var result=JsonSerializer.Serialize(new{mode=args[1],applied=apply,summary,atUtc=DateTime.UtcNow});
Private(Path.Combine(output,args[1]+"-"+preview+".json"),result);Console.WriteLine(result);
static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
static Dictionary<int,string> Capture(IEnumerable<HousingWorkspaceRoom> rooms)=>rooms.SelectMany(r=>r.Occupants.Select(o=>(o.StudentUid,Value:r.Id+":"+JsonSerializer.Serialize(o)))).ToDictionary(x=>x.StudentUid,x=>x.Value);
static void Private(string path,string value){using var stream=new FileStream(path,new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.Write,UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite});using var writer=new StreamWriter(stream);writer.Write(value);}
