using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.Housing;
using Microsoft.Data.SqlClient;

namespace CampusFlow.StudentInformationSystems;

internal static class ElementsCommuterCatalogRecovery
{
    // An individual removal is not a catalog reset: its active version does not
    // end at the transaction that retires both its room and property. Later
    // allocations/deallocations in any replacement catalog supersede this source.
    internal const string Query = """
        SELECT a.StudentUID, currentRoom.HousingPeriodRoomID, oldRoom.OriginalRoomID,
               currentProperty.PropertyName, currentRoom.RoomName, s.FirstName, s.LastName
        FROM StudentLife.HousingPeriodRoomAssignments FOR SYSTEM_TIME ALL a
        JOIN StudentLife.HousingPeriodRooms oldRoom
          ON oldRoom.HousingPeriodRoomID=a.HousingPeriodRoomID AND oldRoom.HousingPeriodID=a.HousingPeriodID
          AND oldRoom.IsDeleted=1 AND a.ValidTo=oldRoom.ValidFrom
        JOIN StudentLife.HousingPeriodProperties oldProperty
          ON oldProperty.HousingPeriodPropertyID=oldRoom.HousingPeriodPropertyID
          AND oldProperty.HousingPeriodID=a.HousingPeriodID AND oldProperty.IsDeleted=1
          AND oldProperty.ValidFrom=oldRoom.ValidFrom
        LEFT JOIN StudentLife.HousingPeriodProperties currentProperty
          ON currentProperty.HousingPeriodID=a.HousingPeriodID AND currentProperty.IsDeleted=0
          AND currentProperty.OriginalPropertyID=oldProperty.OriginalPropertyID
        LEFT JOIN StudentLife.HousingPeriodRooms currentRoom
          ON currentRoom.HousingPeriodPropertyID=currentProperty.HousingPeriodPropertyID
          AND currentRoom.HousingPeriodID=a.HousingPeriodID AND currentRoom.IsDeleted=0
          AND currentRoom.OriginalRoomID=oldRoom.OriginalRoomID
        LEFT JOIN dbo.Student s ON s.StudentUID=a.StudentUID
        WHERE a.HousingPeriodID=@PeriodId AND a.IsDeleted=0
          AND (@StudentUid IS NULL OR a.StudentUID=@StudentUid)
          AND LTRIM(RTRIM(oldProperty.PropertyName)) IN ('Commuter','Commuter Dorm')
          AND NOT EXISTS (
            SELECT 1 FROM StudentLife.HousingPeriodRoomAssignments FOR SYSTEM_TIME ALL later
            JOIN StudentLife.HousingPeriodRooms laterRoom
              ON laterRoom.HousingPeriodRoomID=later.HousingPeriodRoomID
              AND laterRoom.HousingPeriodID=later.HousingPeriodID
            WHERE later.StudentUID=a.StudentUID AND later.HousingPeriodID=a.HousingPeriodID
              AND laterRoom.CreatedOn>oldRoom.CreatedOn AND later.ValidFrom>=a.ValidTo)
        ORDER BY a.StudentUID OPTION (RECOMPILE);
        """;

    internal static async Task<List<RecoveredCommuterAssignment>> ReadAsync(SqlConnection connection, int periodId,
        CancellationToken ct, int? studentUid = null)
    {
        await using var command = new SqlCommand(Query, connection) { CommandTimeout = 60 };
        command.Parameters.Add("@PeriodId", SqlDbType.Int).Value = periodId;
        command.Parameters.Add("@StudentUid", SqlDbType.Int).Value = (object?)studentUid ?? DBNull.Value;
        var assignments = new List<RecoveredCommuterAssignment>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            for (var i=1; i<7; i++)
                if (reader.IsDBNull(i))
                    throw new InvalidOperationException("A commuter assignment's replacement room could not be resolved. The saved roster was not replaced.");
            assignments.Add(new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2),
                reader.GetString(3), reader.GetString(4), (reader.GetString(5)+" "+reader.GetString(6)).Trim()));
        }
        return assignments;
    }
}
