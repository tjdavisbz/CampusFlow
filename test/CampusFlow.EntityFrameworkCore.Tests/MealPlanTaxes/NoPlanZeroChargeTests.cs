using System.Text.Json.Nodes;
using Xunit;
namespace CampusFlow.MealPlanTaxes;
public sealed class NoPlanZeroChargeTests
{
    private static JsonObject Entry()=>new(){["studentUID"]=10,["termCalendarID"]=269,["billingBatchID"]=30,
        ["batchMasterID"]=40,["transDOCID"]=50,["arTypeID"]=0,["amount"]=0m,["debits"]=0m,["credits"]=0m,
        ["description"]="Meal Plan",["refNo"]=""};
    [Fact] public void Exact_zero_value_meal_entry_is_eligible_for_cleanup_without_removing_the_assignment()=>
        Assert.True(ElementsMealPlanBatchService.IsZeroPlanEntry(Entry(),10,269,30,40,50));
    [Theory]
    [InlineData("studentUID",11)] [InlineData("termCalendarID",268)] [InlineData("billingBatchID",31)]
    [InlineData("batchMasterID",41)] [InlineData("transDOCID",51)] [InlineData("arTypeID",1)]
    [InlineData("amount",1)] [InlineData("debits",1)] [InlineData("credits",1)]
    public void Nonzero_or_other_scope_entries_are_never_zero_charge_cleanup_targets(string field,int value)
    {var row=Entry();row[field]=value;Assert.False(ElementsMealPlanBatchService.IsZeroPlanEntry(row,10,269,30,40,50));}
    [Fact] public void An_unrelated_reference_or_description_is_preserved()
    {var row=Entry();row["refNo"]="MANUAL";Assert.False(ElementsMealPlanBatchService.IsZeroPlanEntry(row,10,269,30,40,50));row=Entry();row["description"]="Other charge";Assert.False(ElementsMealPlanBatchService.IsZeroPlanEntry(row,10,269,30,40,50));}
}
