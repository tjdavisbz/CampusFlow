using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.CostTypes;
using CampusFlow.StudentInformationSystems;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace CampusFlow.EntityFrameworkCore.Tests.Housing;

public class StudentStatusContractTests
{
    internal static JsonObject Status()
    {
        var row = new JsonObject();
        foreach (var field in new[] { "studentStatusID", "termCalendarID", "enrollmentStatusID", "academicStatusID", "registrationStatusID", "campusID",
            "collegeLevelID", "costTypeID", "refundTypeID", "ftptStatusID", "residentCommuterID", "gpaGroupingID", "cohortGroupID", "classificationID",
            "vocationID", "gradecatalogID", "institutionalSAPID", "governmentalSAPID" }) row[field] = 0;
        foreach (var field in new[] { "studentLevel", "alert", "financialAid", "chargeInsurance", "commentPosition", "transcriptComment" }) row[field] = "";
        foreach (var field in new[] { "statEffectiveDate", "lastDateOfAttendance", "leaveOfAbsence", "leaveOfAbsenceDue" }) row[field] = null;
        foreach (var field in new[] { "nonStateReporting", "degreeSeeking", "studentWorker" }) row[field] = false;
        row["maxAllowedHours"] = 20m; row["studentStatusID"] = 900; row["termCalendarID"] = 269;
        row["residentCommuterID"] = 1; row["classificationCode"] = "CURRENT"; row["ipedsReportingStatus"] = "Enrolled";
        return row;
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Housing_status_update_preserves_the_current_registration_contract_including_nullable_reporting_fields(bool nullReporting)
    {
        var http = new Handler(); if (nullReporting) { http.Status["classificationCode"] = null; http.Status["ipedsReportingStatus"] = null; }
        using var cache = new MemoryCache(new MemoryCacheOptions()); cache.Set("ThesisElements:MealPlan:IntegrationToken", "test");
        var service = new ThesisElementsMealPlanService(HousingCapacityWriterTests.Config(), cache, new HttpClient(http));
        await service.UpdateHousingStatusAsync("123", 269, 2);
        Assert.Equal(1, http.Puts);
        Assert.Equal(1, http.Status["residentCommuterID"]!.GetValue<int>());
    }
    [Fact] public async Task An_already_correct_housing_status_does_not_send_an_unnecessary_update()
    {
        var http = new Handler(); using var cache = new MemoryCache(new MemoryCacheOptions()); cache.Set("ThesisElements:MealPlan:IntegrationToken", "test");
        await new ThesisElementsMealPlanService(HousingCapacityWriterTests.Config(), cache, new HttpClient(http)).UpdateHousingStatusAsync("123", 269, 1);
        Assert.Equal(0, http.Puts);
    }
    [Theory] [InlineData("classificationCode")] [InlineData("ipedsReportingStatus")]
    public async Task Missing_current_contract_fields_are_not_silently_blank_or_sent_in_an_incomplete_update(string field)
    {
        var http = new Handler(); http.Status.Remove(field);
        using var cache = new MemoryCache(new MemoryCacheOptions()); cache.Set("ThesisElements:MealPlan:IntegrationToken", "test");
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ThesisElementsMealPlanService(HousingCapacityWriterTests.Config(), cache, new HttpClient(http)).UpdateHousingStatusAsync("123", 269, 2));
        Assert.Equal(0, http.Puts);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cost_type_changes_preserve_classification_and_reporting_values_with_the_complete_update_body(bool nullReporting)
    {
        var status = Status(); status["costTypeID"] = 26;
        if (nullReporting) { status["classificationCode"] = null; status["ipedsReportingStatus"] = null; }
        var payload = ElementsCostTypeService.BuildPayload(status);
        var candidate = new CostTypeCandidate(new(123, "test", "Test", 900, 269, "Spring 2027", "MAIN", "Distance Education", null,
            26, "AC", 1, 4, "DE", "Would change"), ElementsCostTypeService.Fingerprint(payload));
        var changed = ElementsCostTypeService.PrepareChange(candidate, payload);
        var expected = (JsonObject)status.DeepClone(); expected["costTypeID"] = 4;
        Assert.True(JsonNode.DeepEquals(expected, changed)); Assert.Equal(26, status["costTypeID"]!.GetValue<int>());
    }
    private sealed class Handler : HttpMessageHandler
    {
        public JsonObject Status = StudentStatusContractTests.Status(); public int Puts;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            JsonNode data;
            if (request.Method == HttpMethod.Get)
            {
                Assert.EndsWith("/student-status-select-items/269/123", request.RequestUri!.AbsolutePath);
                data = new JsonObject { ["registerStatus"] = Status.DeepClone(), ["commuters"] = new JsonArray(
                    new JsonObject { ["uniqueId"] = 1, ["displayText"] = "Current" }, new JsonObject { ["uniqueId"] = 2, ["displayText"] = "New" }) };
            }
            else
            {
                Assert.Equal(HttpMethod.Put, request.Method); Puts++;
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct)); var expected = (JsonObject)Status.DeepClone(); expected["residentCommuterID"] = 2;
                Assert.True(JsonNode.DeepEquals(expected, body));
                data = JsonValue.Create(true)!;
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["isSuccess"] = true, ["data"] = data }.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
}
