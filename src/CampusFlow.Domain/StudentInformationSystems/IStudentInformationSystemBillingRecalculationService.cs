using System;
using System.Threading;
using System.Threading.Tasks;

namespace CampusFlow.StudentInformationSystems;

public interface IStudentInformationSystemBillingRecalculationService
{
    StudentInformationSystemProvider Provider { get; }
    Task RecalculateAsync(string externalStudentId, string externalTermId, Guid operationId, CancellationToken cancellationToken = default);
}

public sealed class BillRefreshBusyException : InvalidOperationException
{
    public const string StudentMessage = "Billing updates are running. Please try your bill review again shortly.";
    public BillRefreshBusyException() : base(StudentMessage) { }
}
