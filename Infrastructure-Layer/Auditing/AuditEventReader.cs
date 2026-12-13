using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Auditing;

public sealed class AuditEventReader : IAuditEventReader
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public AuditEventReader(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public async Task<(IReadOnlyList<AuditEventModel> Rows, int TotalCount)> ReadForOrganizationAsync(
        DateTime? fromUtc,
        DateTime? toUtc,
        string? action,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;

        // Plattformens egna rader har null i TenantId och tillhör ingen klinik.
        // Likheten mot ett konkret Guid utesluter dem automatiskt — men det är
        // avsiktligt och inte en bieffekt.
        var query = _context.AuditEvents
            .AsNoTracking()
            .Where(row =>
                row.TenantId == scope.TenantId &&
                row.OrganizationId == scope.OrganizationId);

        if (fromUtc.HasValue)
        {
            query = query.Where(row => row.OccurredAtUtc >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(row => row.OccurredAtUtc <= toUtc.Value);
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            query = query.Where(row => row.Action == action);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(row => row.OccurredAtUtc)
            .ThenByDescending(row => row.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);

        return (rows, total);
    }
}

/// <summary>
/// Gallringen kör utan klinikscope: den arbetar över hela tabellen, inklusive
/// plattformens egna rader. Den är därför bara nåbar från bakgrundsjobbet och
/// aldrig från ett kundanrop.
/// </summary>
public sealed class AuditEventPurger : IAuditEventPurger
{
    private readonly ElsaBeautyDbContext _context;

    public AuditEventPurger(ElsaBeautyDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyDictionary<string, int>> PurgeExpiredAsync(
        DateTime nowUtc,
        int maxRowsPerRun,
        CancellationToken cancellationToken = default)
    {
        var removed = new Dictionary<string, int>(StringComparer.Ordinal);

        var financialActions = AuditRetentionPolicy.FinancialActionNames;
        var operationalActions = AuditRetentionPolicy.OperationalActionNames;
        var financialCutoff = nowUtc - AuditRetentionPolicy.Financial;
        var operationalCutoff = nowUtc - AuditRetentionPolicy.Operational;
        var accessCutoff = nowUtc - AuditRetentionPolicy.AccessAndDataAccess;

        // Apply each expiry before limiting. Retained financial rows must never
        // pin every batch ahead of newer, already expired operational events.
        var expired = await _context.AuditEvents
            .AsNoTracking()
            .Where(row =>
                (financialActions.Contains(row.Action) && row.OccurredAtUtc <= financialCutoff) ||
                (operationalActions.Contains(row.Action) && row.OccurredAtUtc <= operationalCutoff) ||
                (!financialActions.Contains(row.Action) && !operationalActions.Contains(row.Action) &&
                    row.OccurredAtUtc <= accessCutoff))
            .OrderBy(row => row.OccurredAtUtc)
            .ThenBy(row => row.Id)
            .Take(maxRowsPerRun)
            .Select(row => new { row.Id, row.Action })
            .ToListAsync(cancellationToken);

        if (expired.Count == 0)
        {
            return removed;
        }

        var ids = expired.Select(row => row.Id).ToList();
        await _context.AuditEvents
            .Where(row => ids.Contains(row.Id))
            .ExecuteDeleteAsync(cancellationToken);

        foreach (var row in expired)
        {
            removed[row.Action] = removed.GetValueOrDefault(row.Action) + 1;
        }

        return removed;
    }
}
