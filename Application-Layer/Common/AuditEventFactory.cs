using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

/// <summary>
/// Pure construction of an audit row from server-derived inputs only
/// (ADR 0011). Callers supply the resolved scope, an optional actor
/// override (verified integrations), the server clock and the framework
/// correlation ID — never client-supplied values.
/// </summary>
public static class AuditEventFactory
{
    public static AuditEventModel Create(
        AuditEventDraft draft,
        ResolvedBusinessScope? scope,
        AuditActor? overrideActor,
        DateTime utcNow,
        string? correlationId)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var actor = overrideActor
            ?? (scope?.UserId is { } userId
                ? AuditActor.ForUser(userId)
                : AuditActor.System);

        return new AuditEventModel
        {
            Id = Guid.NewGuid(),
            ActorType = actor.Type,
            ActorId = actor.Id,
            TenantId = draft.PlatformScoped ? null : scope?.TenantId,
            OrganizationId = draft.PlatformScoped ? null : scope?.OrganizationId,
            LocationId = draft.IncludeLocation && !draft.PlatformScoped ? scope?.LocationId : null,
            Action = draft.Action,
            TargetType = draft.TargetType,
            TargetId = draft.TargetId,
            Outcome = draft.Outcome,
            OccurredAtUtc = utcNow,
            CorrelationId = correlationId,
            Metadata = draft.Metadata,
        };
    }
}
