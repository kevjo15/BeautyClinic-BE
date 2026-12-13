namespace Domain_Layer.Models.SaaS;

public enum AuditActorType
{
    User,
    System,
    Integration
}

public enum AuditOutcome
{
    Success,
    Denied,
    Failed
}

/// <summary>
/// Append-only record of one sensitive operation (ADR 0011). Every value is
/// server-derived: scope from the resolved business scope, actor from the
/// authenticated principal/system scope/verified integration identity, and
/// the timestamp from the server clock. Rows are never updated or deleted
/// by application code.
/// </summary>
public sealed class AuditEventModel
{
    public Guid Id { get; set; }
    public AuditActorType ActorType { get; set; }
    public string? ActorId { get; set; }

    // Null only for platform-scoped events (a business operation always has
    // a server-resolved tenant and organization).
    public Guid? TenantId { get; set; }
    public Guid? OrganizationId { get; set; }

    // Set only when the operation's semantics carry a location.
    public Guid? LocationId { get; set; }

    public string Action { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public AuditOutcome Outcome { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public string? CorrelationId { get; set; }

    // Per-action whitelisted payload; never raw request data or PII.
    public string? Metadata { get; set; }
}
