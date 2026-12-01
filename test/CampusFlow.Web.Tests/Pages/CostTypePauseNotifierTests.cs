using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using CampusFlow.CostTypes;
using CampusFlow.Web.BillApprovals;
using CampusFlow.Web.CostTypes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace CampusFlow.Pages;

public class CostTypePauseNotifierTests
{
    private readonly Guid _tenant = Guid.NewGuid(), _owner = Guid.NewGuid();
    private readonly CostTypeConfiguration _config;
    private readonly CostTypeRun _run;
    private readonly IBillApprovalMailSender _mail = Substitute.For<IBillApprovalMailSender>();
    private readonly IRepository<CostTypeConfiguration, Guid> _configs = Substitute.For<IRepository<CostTypeConfiguration, Guid>>();
    private readonly IIdentityUserRepository _users = Substitute.For<IIdentityUserRepository>();
    private readonly IRepository<CostTypeRun, Guid> _runs = Substitute.For<IRepository<CostTypeRun, Guid>>();
    private readonly ICurrentTenant _current = Substitute.For<ICurrentTenant>();
    private readonly Dictionary<string, string?> _settings = new()
    {
        ["App:EnvironmentLabel"] = "NON-PRODUCTION", ["App:SelfUrl"] = "https://my-np.nelson.edu",
        ["BillApproval:Notifications:Enabled"] = "true", ["BillApproval:Notifications:FromAddress"] = "StudentBilling@nelson.edu"
    };
    public CostTypePauseNotifierTests()
    {
        _config = new(Guid.NewGuid(), _tenant, "[]", "Retained rules");
        var schedule = CostTypeAutomationState.Read(_config); schedule.Configure(true, _owner, DateTime.UtcNow);
        schedule.Pause("Paused: an unconfirmed update needs review in Elements."); schedule.Save(_config);
        _run = new(Guid.NewGuid(), _tenant, _config.RulesRevision, "[]", "[]", null); _run.Finish("Needs review");
        _current.Id.Returns(_tenant); _mail.IsConfigured.Returns(true);
        _configs.FindAsync(Arg.Any<Expression<Func<CostTypeConfiguration, bool>>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_config);
        _runs.GetListAsync(Arg.Any<Expression<Func<CostTypeRun, bool>>>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new List<CostTypeRun> { _run });
        _users.FindAsync(_owner, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new IdentityUser(_owner, "staff", "staff@nelson.edu", _tenant));
    }
    private CostTypePauseNotifier Notifier() => new(_configs, _runs, _users, Substitute.For<IUnitOfWorkManager>(),
        _current, _mail, new ConfigurationBuilder().AddInMemoryCollection(_settings).Build(), NullLogger<CostTypePauseNotifier>.Instance);
    [Fact] public async Task A_paused_run_sends_one_alert_to_the_enabling_staff_actor_without_student_details()
    {
        var revision = _config.RulesRevision;
        _mail.SendAsync(Arg.Do<MailMessage>(message =>
        {
            Assert.Equal("staff@nelson.edu", Assert.Single(message.To).Address); Assert.Empty(message.Bcc); Assert.Empty(message.CC); Assert.Empty(message.Attachments);
            Assert.StartsWith("[NONPROD]", message.Subject); Assert.Contains(_run.Id.ToString(), message.Body);
            Assert.Contains("https://my-np.nelson.edu/Admin/StudentBilling/CostTypes", message.Body);
            Assert.DoesNotContain("StudentUid", message.Body); Assert.Equal("StudentBilling@nelson.edu", message.From!.Address);
        })).Returns(Task.CompletedTask);
        await Notifier().CheckAsync(); await Notifier().CheckAsync();
        await _mail.Received(1).SendAsync(Arg.Any<MailMessage>());
        Assert.Equal("Accepted", CostTypePauseNotice.Read(_config)!.Status); Assert.Equal(revision, _config.RulesRevision);
        Assert.False(CostTypeAutomationState.Read(_config).Enabled); Assert.Equal("Needs review", _run.State);
    }
    [Fact] public async Task An_uncertain_send_is_recorded_and_not_resent_every_minute()
    {
        _mail.SendAsync(Arg.Any<MailMessage>()).Returns(Task.FromException(new TimeoutException()));
        await Notifier().CheckAsync(); await Notifier().CheckAsync();
        Assert.Equal("Unconfirmed", CostTypePauseNotice.Read(_config)!.Status); await _mail.Received(1).SendAsync(Arg.Any<MailMessage>());
    }
    [Fact] public async Task An_existing_claim_prevents_duplicate_send_after_process_restart()
    {
        new CostTypePauseNotice(_run.Id, Guid.NewGuid(), _owner, DateTime.UtcNow).Save(_config);
        await Notifier().CheckAsync(); await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }
    [Fact] public async Task Missing_or_disabled_mail_configuration_does_not_consume_the_notice()
    {
        _mail.IsConfigured.Returns(false); await Notifier().CheckAsync();
        _mail.IsConfigured.Returns(true); _settings["BillApproval:Notifications:Enabled"] = "false"; await Notifier().CheckAsync();
        Assert.Null(CostTypePauseNotice.Read(_config)); await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }
    [Fact] public async Task Reviewed_runs_do_not_trigger_an_alert()
    {
        _run.Review(Guid.NewGuid(), DateTime.UtcNow); await Notifier().CheckAsync();
        await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }
    [Fact] public async Task A_running_schedule_does_not_send_a_pause_alert()
    {
        var state = CostTypeAutomationState.Read(_config); state.Configure(true, _owner, DateTime.UtcNow); state.Save(_config);
        await Notifier().CheckAsync(); await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }
    [Fact] public async Task The_original_enabling_actor_remains_the_notification_recipient_when_another_staff_member_turns_it_off()
    {
        var state = CostTypeAutomationState.Read(_config); state.Configure(false, Guid.NewGuid(), DateTime.UtcNow); state.Save(_config);
        await Notifier().CheckAsync(); Assert.Equal(_owner, CostTypePauseNotice.Read(_config)!.RecipientUserId);
    }
    [Fact] public async Task A_concurrent_claim_failure_sends_no_email()
    {
        _configs.UpdateAsync(_config, true, Arg.Any<CancellationToken>()).Returns(Task.FromException<CostTypeConfiguration>(new AbpDbConcurrencyException()));
        await Notifier().CheckAsync(); await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }
    [Fact] public async Task A_disabled_or_deleted_staff_account_is_not_an_alert_destination()
    {
        _users.FindAsync(_owner, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns((IdentityUser?)null);
        await Notifier().CheckAsync(); Assert.Null(CostTypePauseNotice.Read(_config)); await _mail.DidNotReceiveWithAnyArgs().SendAsync(default!);
    }
}
