using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.AuditCommands.PurgeExpiredAuditEvents;

/// <summary>
/// ADR 0011 lämnade kvarhållningstiden öppen och sköt in tidsindex för att göra
/// gallring möjlig senare. Detta är den gallringen.
///
/// <para><b>Att radera auditrader bryter mot append-only.</b> Det är avsiktligt
/// och begränsat: bara rader vars period löpt ut, aldrig utifrån vem de handlar
/// om, och gallringen antecknar själv hur mycket den tog bort. Utan den
/// anteckningen skulle en tom logg inte gå att skilja från en gallrad.</para>
/// </summary>
public sealed class PurgeExpiredAuditEventsCommandHandler
    : IRequestHandler<PurgeExpiredAuditEventsCommand, OperationResult<int>>
{
    private readonly IAuditEventPurger _purger;
    private readonly IAuditEventWriter _audit;

    public PurgeExpiredAuditEventsCommandHandler(
        IAuditEventPurger purger,
        IAuditEventWriter audit)
    {
        _purger = purger;
        _audit = audit;
    }

    public async Task<OperationResult<int>> Handle(
        PurgeExpiredAuditEventsCommand request,
        CancellationToken cancellationToken)
    {
        var removed = await _purger.PurgeExpiredAsync(
            DateTime.UtcNow, request.MaxRows, cancellationToken);

        var total = removed.Values.Sum();
        if (total == 0)
        {
            // Ingen anteckning när ingenting hände. En rad per tom körning skulle
            // fylla loggen med bevis på att inget behövde bevisas.
            return OperationResult<int>.Success(0);
        }

        await _audit.AppendBestEffortAsync(
            new AuditEventDraft(
                AuditActions.AuditLogPurged,
                AuditTargetTypes.AuditLog,
                "retention",
                AuditOutcome.Success,
                Metadata: AuditMetadata.AuditLogPurge(total, removed.Count),
                PlatformScoped: true),
            cancellationToken);

        return OperationResult<int>.Success(total);
    }
}
