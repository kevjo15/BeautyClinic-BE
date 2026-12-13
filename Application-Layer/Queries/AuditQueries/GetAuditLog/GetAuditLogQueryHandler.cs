using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Queries.AuditQueries.GetAuditLog;

/// <summary>
/// ADR 0011: händelseloggen får läsas av den som administrerar organisationen,
/// och bara för den egna kliniken.
///
/// <para><b>Läsningen är själv en mandatory auditerad händelse.</b> ADR 0011
/// tillåter best-effort för vanliga läsningar, men den här läsningen är av
/// bevisningen. Kan vi inte anteckna vem som läste den, serveras den inte —
/// samma regel som redan gäller för export av kunddata.</para>
/// </summary>
public sealed class GetAuditLogQueryHandler
    : IRequestHandler<GetAuditLogQuery, OperationResult<AuditLogPageDTO>>
{
    public const int MaxPageSize = 100;

    private readonly IAuditEventReader _reader;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public GetAuditLogQueryHandler(
        IAuditEventReader reader,
        IOrganizationAdministrationAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _reader = reader;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<OperationResult<AuditLogPageDTO>> Handle(
        GetAuditLogQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();

        var pageSize = Math.Clamp(request.PageSize <= 0 ? 25 : request.PageSize, 1, MaxPageSize);
        var page = Math.Max(request.Page, 1);

        // Antecknas före läsningen. Kastar den serveras ingenting.
        await _audit.AppendRequiredAsync(
            new AuditEventDraft(
                AuditActions.AuditLogRead,
                AuditTargetTypes.AuditLog,
                // Målet är loggen som helhet; ett radintervall är inte ett objekt.
                "organization",
                AuditOutcome.Success,
                Metadata: AuditMetadata.AuditLogRead(page, pageSize, request.Action)),
            cancellationToken);

        var (rows, total) = await _reader.ReadForOrganizationAsync(
            request.FromUtc,
            request.ToUtc,
            string.IsNullOrWhiteSpace(request.Action) ? null : request.Action.Trim(),
            (page - 1) * pageSize,
            pageSize,
            cancellationToken);

        var entries = rows
            .Select(row => new AuditLogEntryDTO(
                row.Id,
                row.Action,
                row.TargetType,
                row.TargetId,
                row.Outcome.ToString(),
                row.ActorType.ToString(),
                row.ActorId,
                row.OccurredAtUtc,
                row.Metadata))
            .ToList();

        return OperationResult<AuditLogPageDTO>.Success(
            new AuditLogPageDTO(entries, total, page, pageSize));
    }
}
