using System;
using System.Text.Json;
using Volo.Abp.Data;

namespace CampusFlow.CostTypes;

public sealed record CostTypePauseNotice(Guid RunId, Guid OperationId, Guid RecipientUserId,
    DateTime AttemptedAtUtc, string Status = "Sending", DateTime? AcceptedAtUtc = null)
{
    public static CostTypePauseNotice? Read(CostTypeConfiguration configuration) =>
        configuration.GetProperty<string>("CostTypePauseNoticeV1") is string json
            ? JsonSerializer.Deserialize<CostTypePauseNotice>(json) : null;
    public void Save(CostTypeConfiguration configuration)
    {
        configuration.EnsureRulesRevision();
        configuration.SetProperty("CostTypePauseNoticeV1", JsonSerializer.Serialize(this));
    }
}
