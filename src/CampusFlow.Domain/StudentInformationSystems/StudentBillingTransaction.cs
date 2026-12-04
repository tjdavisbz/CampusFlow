using System;

namespace CampusFlow.StudentInformationSystems;

public sealed record StudentBillingTransaction(
    StudentInformationSystemProvider Provider,
    string ExternalTransactionId,
    string? ExternalTermId,
    string TermCode,
    string TermName,
    DateTime TransactionDate,
    string Description,
    decimal Debit,
    decimal Credit,
    decimal BalanceChange,
    bool IsPending,
    bool IsVoided)
{
    // Only identified payment documents qualify; financial aid and card fees do not.
    public decimal PaymentCreditAmount { get; init; }
}
