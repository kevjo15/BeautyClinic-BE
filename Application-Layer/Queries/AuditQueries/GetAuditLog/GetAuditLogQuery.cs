using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.AuditQueries.GetAuditLog;

/// <summary>Klinikens egen händelselogg. Aldrig någon annans, aldrig plattformens.</summary>
public sealed record GetAuditLogQuery(
    DateTime? FromUtc,
    DateTime? ToUtc,
    string? Action,
    int Page,
    int PageSize) : IRequest<OperationResult<AuditLogPageDTO>>;
