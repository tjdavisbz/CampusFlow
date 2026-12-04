using System;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.CourseSelections;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Volo.Abp.DependencyInjection;

namespace CampusFlow.EntityFrameworkCore.CourseSelections;

// Serializes the final seat check and registration across CampusFlow instances.
// Closing the connection releases this lock, including after a failed request.
public sealed class CourseSectionCapacityLock(IConfiguration config) : ICourseSectionCapacityLock,ITransientDependency
{
    public async Task<IAsyncDisposable> AcquireAsync(string termId,string offeringId,CancellationToken ct=default)
    {
        if(!int.TryParse(termId,out var term)||term<=0||!int.TryParse(offeringId,out var offering)||offering<=0)
            throw new ArgumentException("A valid course section and term are required.");
        var connection=new NpgsqlConnection(config.GetConnectionString("Default"));
        try
        {
            await connection.OpenAsync(ct);
            await using var command=new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@Resource,0))",connection){CommandTimeout=60};
            command.Parameters.AddWithValue("Resource",$"CampusFlow:CourseCapacity:{term}:{offering}");
            await command.ExecuteNonQueryAsync(ct);
            return new Lease(connection,$"CampusFlow:CourseCapacity:{term}:{offering}");
        }
        catch {await connection.DisposeAsync();throw;}
    }
    private sealed class Lease(NpgsqlConnection connection,string resource) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            // Explicit release is required before returning a pooled connection.
            try { await using var release=new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended(@Resource,0))",connection);release.Parameters.AddWithValue("Resource",resource);await release.ExecuteNonQueryAsync(); }
            finally {await connection.DisposeAsync();}
        }
    }
}
