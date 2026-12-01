using System;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using NSubstitute;
using Xunit;

namespace CampusFlow.MealPlanTaxes;

public class MealPlanBatchDestinationTests
{
    private readonly IElementsSharedMealPlanBatchProvider _provider=Substitute.For<IElementsSharedMealPlanBatchProvider>();
    private static SharedBillingBatchIdentity Row(int id,string comment="Meal Plan Charges")=>new(id,comment,"Open",2,true);
    [Fact] public async Task Removal_uses_the_apps_live_destination_even_when_reporting_also_contains_a_staff_owned_header()
    {
        _provider.FindExistingAsync(Arg.Any<CancellationToken>()).Returns((int?)301);
        Assert.Equal(301,await ElementsMealPlanTaxReadModel.ResolveBatchAsync(100,true,[Row(301),Row(302)],false,_provider));
        await _provider.DidNotReceiveWithAnyArgs().EnsureAsync(default);
    }
    [Fact] public async Task Removal_needs_no_new_header_when_only_other_users_headers_remain()
    {
        _provider.FindExistingAsync(Arg.Any<CancellationToken>()).Returns((int?)null);
        Assert.Equal(100,await ElementsMealPlanTaxReadModel.ResolveBatchAsync(100,true,[Row(301),Row(302)],false,_provider));
        await _provider.DidNotReceiveWithAnyArgs().EnsureAsync(default);
    }
    [Fact] public async Task A_repurposed_preferred_header_is_still_rejected_when_no_app_destination_exists()
    {
        _provider.FindExistingAsync(Arg.Any<CancellationToken>()).Returns((int?)null);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ElementsMealPlanTaxReadModel.ResolveBatchAsync(100,true,[Row(100,"Other charges")],false,_provider));
        await _provider.DidNotReceiveWithAnyArgs().EnsureAsync(default);
    }
    [Fact] public async Task A_new_charge_prepares_a_destination_instead_of_using_removal_fallback()
    {
        _provider.EnsureAsync(Arg.Any<CancellationToken>()).Returns(301);
        Assert.Equal(301,await ElementsMealPlanTaxReadModel.ResolveBatchAsync(100,true,[],true,_provider));
        await _provider.DidNotReceiveWithAnyArgs().FindExistingAsync(default);
    }
    [Fact] public async Task Legacy_tax_only_configuration_keeps_its_existing_destination_and_does_not_create_shared_headers()
    {
        Assert.Equal(100,await ElementsMealPlanTaxReadModel.ResolveBatchAsync(100,false,[Row(100,"CampusFlow meal-plan sales tax")],true,_provider));
        Assert.Empty(_provider.ReceivedCalls());
    }
}
