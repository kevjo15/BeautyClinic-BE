namespace Application_Layer.DTOs;

/// <summary>
/// En rad ur händelseloggen. Bär id:n och utfall — aldrig namn, e-post eller
/// telefonnummer. Den som läser loggen ser vad som hände, inte vem personen är.
/// </summary>
public sealed record AuditLogEntryDTO(
    Guid Id,
    string Action,
    string TargetType,
    string TargetId,
    string Outcome,
    string ActorType,
    string? ActorId,
    DateTime OccurredAtUtc,
    string? Metadata);

public sealed record AuditLogPageDTO(
    IReadOnlyList<AuditLogEntryDTO> Entries,
    int TotalCount,
    int Page,
    int PageSize);
