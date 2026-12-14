using Domain_Layer.Models.SaaS;

namespace Application_Layer.Interfaces;

/// <summary>
/// Läsning och gallring av auditströmmen — medvetet skilt från
/// <see cref="IAuditEventWriter"/>, som är append-only och inte ska ha någon
/// delete på sig. En klinik som får läsa sina egna rader ska aldrig kunna se en
/// annan kliniks, och plattformens egna rader (kontoradering) hör inte till
/// någon klinik alls.
/// </summary>
public interface IAuditEventReader
{
    /// <summary>
    /// Klinikens egna rader, nyast först. Sidindelad eftersom strömmen växer
    /// obegränsat mellan gallringarna.
    /// </summary>
    Task<(IReadOnlyList<AuditEventModel> Rows, int TotalCount)> ReadForOrganizationAsync(
        DateTime? fromUtc,
        DateTime? toUtc,
        string? action,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Gallringen. Bryter medvetet append-only-regeln och är därför sin egen
/// kontraktsyta: det ska synas i koden var rader kan försvinna.
/// </summary>
public interface IAuditEventPurger
{
    /// <summary>
    /// Tar bort rader vars period löpt ut. Gränsen per handling avgörs av
    /// <c>AuditRetentionPolicy</c>. Returnerar antal borttagna per handling så
    /// gallringen själv kan redovisas.
    /// </summary>
    Task<IReadOnlyDictionary<string, int>> PurgeExpiredAsync(
        DateTime nowUtc,
        int maxRowsPerRun,
        CancellationToken cancellationToken = default);
}
