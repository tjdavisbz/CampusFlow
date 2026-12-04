using System;
using System.Threading;
using System.Threading.Tasks;
namespace CampusFlow.CourseSelections;

public interface ICourseSectionCapacityLock
{
    Task<IAsyncDisposable> AcquireAsync(string termId,string offeringId,CancellationToken ct=default);
}
