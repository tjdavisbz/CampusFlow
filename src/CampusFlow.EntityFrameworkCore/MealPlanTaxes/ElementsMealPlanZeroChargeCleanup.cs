using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.StudentInformationSystems;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace CampusFlow.MealPlanTaxes;

public sealed partial class ElementsMealPlanBatchService
{
    private async Task RemoveZeroPlanEntriesAsync(int student,StudentMealPlanAssignment assignment,CancellationToken ct)
    {
        await using var db=new SqlConnection(_config.GetConnectionString("ThesisElementsReadOnly"));
        await db.OpenAsync(ct);
        await using var query=new SqlCommand("""
            SELECT b.BillingBatchID,b.BatchMasterID,p.TransDocID
            FROM StudentLife.MealPlanStudentAssignments a
            JOIN StudentLife.MealPlans p ON p.MealPlanID=a.MealPlanID
            JOIN dbo.BillingBatch b ON b.OwnerUID=a.StudentUID AND b.TermCalendarID=p.TermCalendarID AND b.TransDocID=p.TransDocID
            JOIN dbo.BatchMaster m ON m.BatchMasterID=b.BatchMasterID
            WHERE a.StudentUID=@Student AND a.AssignmentID=@Assignment AND p.MealPlanID=@Plan
              AND p.TermCalendarID=@Term AND p.Amount=0 AND LTRIM(RTRIM(p.MealPlanName)) IN ('No Plan','No Meal Plan')
              AND COALESCE(b.Debits,0)=0 AND COALESCE(b.Credits,0)=0 AND COALESCE(b.ARTypeID,0)=0
              AND COALESCE(b.RefNo,'')='' AND LTRIM(RTRIM(b.Description))='Meal Plan'
              AND m.Comment='Meal Plan Charges' AND m.Status='Open' AND m.TermBased=1 AND m.SourceModuleID IN (2,15);
            """,db){CommandTimeout=20};
        query.Parameters.AddWithValue("@Student",student);query.Parameters.AddWithValue("@Assignment",assignment.AssignmentId);
        query.Parameters.AddWithValue("@Plan",assignment.MealPlanId);query.Parameters.AddWithValue("@Term",assignment.TermCalendarId);
        var entries=new List<(int Id,int Batch,int Document)>();
        await using(var reader=await query.ExecuteReaderAsync(ct))
            while(await reader.ReadAsync(ct))entries.Add((reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2)));
        if(entries.Count==0)return;
        var token=await Token(ct);
        foreach(var entry in entries)
        {
            async Task<JsonArray> LiveRows()
            {
                using var request=Request(HttpMethod.Get,$"/api/billing/cashier-entry/batches/batch-entries-list/{student}/{entry.Batch}",token);
                using var response=await _http.SendAsync(request,ct);
                var data=(await Read(response,ct))["data"] as JsonObject ?? throw new InvalidOperationException("Elements returned no meal batch data.");
                return data["batchEntriesList"] is null ? [] : data["batchEntriesList"] as JsonArray ?? throw new InvalidOperationException("Elements returned invalid meal batch entries.");
            }
            var rows=await LiveRows();JsonObject? current=null;
            foreach(var value in rows)
                if(value is JsonObject row && Int(row,"billingBatchID")==entry.Id)current=row;
            if(current is null)continue;
            if(!IsZeroPlanEntry(current,student,assignment.TermCalendarId,entry.Id,entry.Batch,entry.Document))
                throw new InvalidOperationException("The No Plan charge changed before cleanup. The meal-plan assignment is retained.");
            using var remove=Request(HttpMethod.Delete,$"/api/billing/cashier-entry/batches/batch-entry/{entry.Id}",token);
            using var reply=await _http.SendAsync(remove,ct);await Read(reply,ct);
            foreach(var value in await LiveRows())
                if(value is JsonObject row && Int(row,"billingBatchID")==entry.Id)
                    throw new InvalidOperationException("No Plan is assigned; its zero-dollar entry cleanup could not yet be confirmed.");
        }
    }
    internal static bool IsZeroPlanEntry(JsonObject row,int student,int term,int entry,int batch,int document) =>
        Int(row,"studentUID")==student && Int(row,"termCalendarID")==term && Int(row,"billingBatchID")==entry &&
        Int(row,"batchMasterID")==batch && Int(row,"transDOCID")==document && Int(row,"arTypeID")==0 &&
        Amount(row,"amount")==0 && Amount(row,"debits")==0 && Amount(row,"credits")==0 &&
        Text(row,"description").Trim()=="Meal Plan" && Text(row,"refNo").Trim()=="";
}
