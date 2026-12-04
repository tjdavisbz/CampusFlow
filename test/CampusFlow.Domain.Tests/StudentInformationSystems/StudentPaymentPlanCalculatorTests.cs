using System.Collections.Generic;
using System.Linq;
using Shouldly;
using Xunit;

namespace CampusFlow.StudentInformationSystems;

public class StudentPaymentPlanCalculatorTests
{
    private static readonly StudentPaymentPlanPolicy Policy = new(
        100m, 3m, 3500m, 1500m,
        new[] { "Residential Undergraduate" },
        new[] { "September 30", "October 30", "November 30", "December 30" },
        new[] { "February 28", "March 30", "April 30", "May 30" },
        new[] { "July 15", "August 15" });

    [Fact]
    public void Should_apply_residential_minimum_and_split_the_remainder()
    {
        var plan = StudentPaymentPlanCalculator.Calculate(
            10_000m, 2_000m, "Fall 2026",
            new StudentPaymentPlanContext("Full Time", "Residential Undergraduate", false), Policy);

        plan.Balance.ShouldBe(10_100m);
        plan.Installments.Count.ShouldBe(5);
        plan.Installments[0].Amount.ShouldBe(1_500m);
        plan.Installments.ShouldAllBe(x => x.Amount >= 0m);
        plan.Installments.Sum(x => x.Amount).ShouldBe(8_100m);
    }

    [Fact]
    public void Should_use_three_payments_for_summer_and_preserve_cents()
    {
        var plan = StudentPaymentPlanCalculator.Calculate(
            3_412.01m, 0m, "Summer 2026",
            new StudentPaymentPlanContext("Part Time", "Distance Education", true), Policy);

        plan.Installments.Count.ShouldBe(3);
        plan.Installments.Sum(x => x.Amount).ShouldBe(plan.RemainingBalance);
        plan.Installments[1].DueDescription.ShouldBe("July 15");
    }
}

public class DownPaymentRegressionTests
{
    private static readonly StudentPaymentPlanPolicy Policy=new(100m,3m,3500m,1500m,
        new[]{"Residential Undergraduate","American Indian College"},new[]{"September 30"},new[]{"February 28","March 30","April 30","May 30"},new[]{"July 15"});
    [Theory]
    [InlineData("Residential Undergraduate",true,3500)]
    [InlineData("American Indian College",true,3500)]
    [InlineData(" residential undergraduate ",false,3500)]
    [InlineData("Distance Education",false,1500)]
    public void Configured_attendance_controls_the_minimum_not_a_stale_housing_flag(string attendance,bool commuter,int expected)
    {
        var plan=StudentPaymentPlanCalculator.Calculate(10000,0,"Spring 2027",new("Full Time",attendance,commuter),Policy);
        plan.Installments[0].Amount.ShouldBe(expected);
    }
    [Theory]
    [InlineData(0,500)] [InlineData(200,300)] [InlineData(500,0)] [InlineData(1000,0)] [InlineData(2500,0)]
    public void Prior_payments_satisfy_the_initial_requirement_without_reducing_the_remaining_balance_twice(int paid,int expected)
    {
        var plan=StudentPaymentPlanCalculator.Calculate(7270m-paid,1000,"Spring 2027",new("Full Time","Distance Education",false),Policy,paid);
        plan.Installments[0].Amount.ShouldBe(expected);
        plan.RemainingBalance.ShouldBe(7370m-paid-1000);
        plan.Installments.Sum(x=>x.Amount).ShouldBe(plan.RemainingBalance);
    }
    [Fact]
    public void A_small_balance_caps_the_first_installment_and_never_creates_negative_installments()
    {
        var plan=StudentPaymentPlanCalculator.Calculate(100,0,"Spring 2027",new("Full Time","Distance Education",false),Policy,500);
        plan.Installments[0].Amount.ShouldBe(200);
        plan.Installments.Sum(x=>x.Amount).ShouldBe(200);
        plan.Installments.ShouldAllBe(x=>x.Amount>=0);
    }
}
