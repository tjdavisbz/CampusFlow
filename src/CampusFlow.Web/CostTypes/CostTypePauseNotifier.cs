using System;
using System.Linq;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.CostTypes;
using CampusFlow.Web.BillApprovals;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace CampusFlow.Web.CostTypes;

public sealed class CostTypePauseNotifier(IRepository<CostTypeConfiguration, Guid> configurations,
    IRepository<CostTypeRun, Guid> runs, IIdentityUserRepository users, IUnitOfWorkManager units,
    ICurrentTenant tenant, IBillApprovalMailSender sender, IConfiguration configuration,
    ILogger<CostTypePauseNotifier> logger) : ITransientDependency
{
    public async Task CheckAsync(CancellationToken ct = default)
    {
        if (tenant.Id is not Guid tenantId || !sender.IsConfigured ||
            !configuration.GetValue<bool>("BillApproval:Notifications:Enabled")) return;
        CostTypePauseNotice notice; string address;
        try
        {
            using var claim = units.Begin(requiresNew: true, isTransactional: true);
            var config = await configurations.FindAsync(x => x.TenantId == tenantId, cancellationToken: ct);
            if (config is null) return;
            var schedule = CostTypeAutomationState.Read(config);
            if (schedule.Enabled || !schedule.LastOutcome.StartsWith("Paused:", StringComparison.Ordinal)) return;
            var blockers = await CostTypeRunExecutor.BlockingRunsAsync(runs, tenantId);
            var run = blockers.FirstOrDefault();
            if (run is null || CostTypePauseNotice.Read(config)?.RunId == run.Id) return;
            var owner = schedule.NotificationUserId ?? schedule.ChangedBy;
            if (owner is null) return;
            var user = await users.FindAsync(owner.Value, cancellationToken: ct);
            if (user is null || !user.IsActive || !MailAddress.TryCreate(user.Email, out var recipient)) return;
            // In nonprod this is the staff actor who enabled the schedule, never a
            // student, bookstore recipient or production distribution list.
            address = recipient.Address;
            notice = new(run.Id, Guid.NewGuid(), owner.Value, DateTime.UtcNow);
            notice.Save(config);
            await configurations.UpdateAsync(config, autoSave: true, cancellationToken: ct);
            await claim.CompleteAsync(ct);
        }
        catch (AbpDbConcurrencyException) { return; } // Another instance claimed this notice.

        var status = "Unconfirmed"; DateTime? accepted = null;
        try
        {
            using var message = Create(configuration, address, notice);
            await sender.SendAsync(message);
            status = "Accepted"; accepted = DateTime.UtcNow;
        }
        catch (Exception exception)
        {
            // Persist the attempted send. An uncertain reply must not send another
            // copy every minute or interfere with the cost-type run outcome.
            logger.LogWarning(exception, "Cost-type pause notification could not be confirmed for run {RunId}.", notice.RunId);
        }
        using var finish = units.Begin(requiresNew: true, isTransactional: true);
        var current = await configurations.FindAsync(x => x.TenantId == tenantId, cancellationToken: ct);
        if (current is not null && CostTypePauseNotice.Read(current)?.OperationId == notice.OperationId)
        {
            (notice with { Status = status, AcceptedAtUtc = accepted }).Save(current);
            await configurations.UpdateAsync(current, autoSave: true, cancellationToken: ct);
        }
        await finish.CompleteAsync(ct);
    }

    internal static MailMessage Create(IConfiguration configuration, string recipient, CostTypePauseNotice notice)
    {
        var np = BillApprovalNotification.IsNonProduction(configuration);
        var root = configuration["App:SelfUrl"]?.TrimEnd('/') ?? throw new InvalidOperationException("Portal address is unavailable.");
        if (!Uri.TryCreate(root, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length > 0)
            throw new InvalidOperationException("Portal address is invalid.");
        var message = new MailMessage
        {
            From = new MailAddress(configuration["BillApproval:Notifications:FromAddress"] ?? "StudentBilling@nelson.edu"),
            Subject = (np ? "[NONPROD] " : "") + "CampusFlow cost-type automatic updates paused",
            Body = "Automatic cost-type updates have paused because an update needs review. No further automatic updates will start until the run is reviewed and the schedule is turned on again.\n\n" +
                "Open Cost Type Rules and review the run details and the affected record in Elements:\n" + root + "/Admin/StudentBilling/CostTypes\n\n" +
                "Run reference: " + notice.RunId + "\n\nThis message contains no student details.",
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(recipient));
        message.Headers.Add("X-CampusFlow-Operation-ID", notice.OperationId.ToString());
        return message;
    }
}
