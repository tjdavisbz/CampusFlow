using System.Threading.Tasks;
using CampusFlow.Housing;
using CampusFlow.StudentInformationSystems;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CampusFlow.EntityFrameworkCore;

public class TermAttendanceTests
{
    [Theory]
    [InlineData(268,"Residential Undergraduate",true)]
    [InlineData(269,"Distance Education",false)]
    [InlineData(270,"Residential Undergraduate",true)]
    [InlineData(271,"Residential Undergraduate",true)]
    public async Task Eligibility_uses_the_selected_terms_override_and_falls_back_only_when_it_is_blank_or_missing(int term,string expected,bool housingRequired)
    {
        await using var connection=new SqliteConnection("Data Source=:memory:");await connection.OpenAsync();
        await using var setup=connection.CreateCommand();setup.CommandText="""
            ATTACH DATABASE ':memory:' AS dbo;
            CREATE TABLE dbo.CAMS_Student_View(StudentUID INTEGER, AttendanceType TEXT);
            CREATE TABLE dbo.CAMS_StudentStatus_View(StudentStatusID INTEGER, StudentUID INTEGER, TermCalendarID INTEGER);
            CREATE TABLE dbo.CAMS_StudentStatusUserDefined_View(StudentStatusID INTEGER,UDefLookup1Value TEXT);
            INSERT INTO dbo.CAMS_Student_View VALUES(10,'Residential Undergraduate'),(20,'Residential Undergraduate');
            INSERT INTO dbo.CAMS_StudentStatus_View VALUES(1,10,268),(2,10,269),(3,10,270),(4,20,269);
            INSERT INTO dbo.CAMS_StudentStatusUserDefined_View VALUES(1,'Residential Undergraduate'),(2,'  Distance Education  '),(3,'  '),(4,'American Indian College');
            """;await setup.ExecuteNonQueryAsync();
        await using var query=connection.CreateCommand();query.CommandText=ElementsTermAttendanceSql.Query;
        query.Parameters.AddWithValue("@StudentUid",10);query.Parameters.AddWithValue("@TermId",term);
        var actual=(string)(await query.ExecuteScalarAsync())!;Assert.Equal(expected,actual);
        var eligibility=new StudentHousingEligibility(actual,"MAIN",null);
        Assert.Equal(housingRequired,eligibility.HousingRequired);Assert.Equal(housingRequired,eligibility.MealPlanEligible);
    }
    [Theory][InlineData("Residential Undergraduate","Distance Education")][InlineData("Distance Graduate","Residential Undergraduate")]
    public async Task Payment_plan_attendance_uses_the_same_term_override_as_housing(string admissions,string term)
    {
        await using var connection=new SqliteConnection("Data Source=:memory:");await connection.OpenAsync();
        await using var query=connection.CreateCommand();query.CommandText=$"SELECT {ElementsTermAttendanceSql.PreferTerm("Admissions.DisplayText")} FROM (SELECT @Term AS UDefLookup1Value) AttendanceUDef CROSS JOIN (SELECT @Admissions AS DisplayText) Admissions";
        query.Parameters.AddWithValue("@Term",term);query.Parameters.AddWithValue("@Admissions",admissions);
        Assert.Equal(term,await query.ExecuteScalarAsync());
    }
}
