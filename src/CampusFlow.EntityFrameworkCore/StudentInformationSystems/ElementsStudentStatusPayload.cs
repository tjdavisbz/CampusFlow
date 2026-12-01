using System;
using System.Text.Json.Nodes;

namespace CampusFlow.StudentInformationSystems;

// Current Registration UpdateStudentStatusRequest contract. The final two fields
// must be included even when null: Elements rejects the older incomplete body.
internal static class ElementsStudentStatusPayload
{
    internal static JsonObject Build(JsonObject source)
    {
        string[] fields = ["studentStatusID", "termCalendarID", "statEffectiveDate", "enrollmentStatusID",
            "academicStatusID", "registrationStatusID", "campusID", "alert", "collegeLevelID", "studentLevel",
            "costTypeID", "refundTypeID", "ftptStatusID", "maxAllowedHours", "financialAid", "residentCommuterID",
            "gpaGroupingID", "cohortGroupID", "classificationID", "vocationID", "chargeInsurance", "gradecatalogID",
            "nonStateReporting", "degreeSeeking", "lastDateOfAttendance", "institutionalSAPID", "studentWorker",
            "governmentalSAPID", "commentPosition", "transcriptComment", "leaveOfAbsence", "leaveOfAbsenceDue",
            "classificationCode", "ipedsReportingStatus"];
        var result = new JsonObject();
        foreach (var field in fields)
        {
            if (!source.ContainsKey(field))
                throw new InvalidOperationException("Elements omitted a student status field; no status change was sent.");
            result[field] = source[field]?.DeepClone();
        }
        return result;
    }
}
