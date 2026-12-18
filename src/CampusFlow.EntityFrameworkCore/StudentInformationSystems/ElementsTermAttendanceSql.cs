using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace CampusFlow.StudentInformationSystems;

internal static class ElementsTermAttendanceSql
{
    internal const string Join = "LEFT JOIN dbo.CAMS_StudentStatusUserDefined_View AttendanceUDef ON AttendanceUDef.StudentStatusID=SS.StudentStatusID";
    internal static string PreferTerm(string admissionsColumn) =>
        $"COALESCE(NULLIF(LTRIM(RTRIM(AttendanceUDef.UDefLookup1Value)), ''), NULLIF(LTRIM(RTRIM({admissionsColumn})), ''), 'Unknown')";
    internal static readonly string Query = $"""
        SELECT {PreferTerm("S.AttendanceType")}
        FROM dbo.CAMS_Student_View S
        LEFT JOIN dbo.CAMS_StudentStatus_View SS ON SS.StudentUID=S.StudentUID AND SS.TermCalendarID=@TermId
        {Join}
        WHERE S.StudentUID=@StudentUid;
        """;

    internal static async Task<string> ReadAsync(SqlConnection connection, int studentUid, int? termId, CancellationToken ct)
    {
        await using var command = new SqlCommand(Query, connection) { CommandTimeout = 60 };
        command.Parameters.Add("@StudentUid", SqlDbType.Int).Value = studentUid;
        command.Parameters.Add("@TermId", SqlDbType.Int).Value = (object?)termId ?? DBNull.Value;
        await using var rows = await command.ExecuteReaderAsync(ct);
        var attendance = await rows.ReadAsync(ct) ? rows.GetString(0) : "Unknown";
        if (await rows.ReadAsync(ct)) throw new InvalidOperationException("The student has multiple status records for this term.");
        return attendance;
    }
}
