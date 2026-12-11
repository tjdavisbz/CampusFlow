using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Auditing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace CampusFlow.AccountRecovery;

[DisableAuditing]
public sealed class AccountRecoveryQuestionStore(IRepository<RecoveryVerification, Guid> rows,
    IDbContextProvider<CampusFlowDbContext> contexts, ICurrentTenant tenant, IUnitOfWorkManager units)
    : IAccountRecoveryQuestionStore, ITransientDependency
{
    public async Task<bool> SaveAsync(int studentUid, string? expectedFingerprint, int questionId, string question,
        string currentAnswer, string answer, CancellationToken ct = default)
    {
        var owner = RecoveryStoreScope.Owner(tenant);
        if (studentUid <= 0) return false;
        using var unit = units.Begin(requiresNew: true, isTransactional: true);
        var db = await contexts.GetDbContextAsync();
        if (db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"RecoveryQuestion:{owner}:{studentUid}"},0))", ct);
        var matches = await (await rows.GetQueryableAsync()).Where(x => x.TenantId == owner && x.StudentUid == studentUid).Take(2).ToListAsync(ct);
        if (matches.Count > 1) return false;
        var row = matches.SingleOrDefault();
        if (row is null)
        {
            if (expectedFingerprint is not null) return false;
            await rows.InsertAsync(RecoveryVerification.Enroll(Guid.NewGuid(), owner, studentUid, questionId, question, answer), true, ct);
        }
        else
        {
            if (row.IsBlocked || !string.Equals(row.SourceFingerprint, expectedFingerprint, StringComparison.Ordinal) ||
                (row.QuestionId.HasValue && !RecoveryAnswerHash.Verify(currentAnswer, row.AnswerHash))) return false;
            row.SetQuestion(questionId, question, answer);
            await rows.UpdateAsync(row, true, ct);
        }
        await unit.CompleteAsync(ct);
        return true;
    }
}
