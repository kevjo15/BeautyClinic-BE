using System.Diagnostics;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure_Layer.Auditing;

public sealed class AuditEventWriter : IAuditEventWriter
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly IBusinessScopeInitializer _scopeState;
    private readonly IAuditActorContext _actorContext;
    private readonly ILogger<AuditEventWriter> _logger;
    private readonly List<AuditEventModel> _staged = [];

    public AuditEventWriter(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor,
        IBusinessScopeInitializer scopeState,
        IAuditActorContext actorContext,
        ILogger<AuditEventWriter> logger)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
        _scopeState = scopeState;
        _actorContext = actorContext;
        _logger = logger;
    }

    public void StageMandatory(AuditEventDraft draft)
    {
        var model = Create(draft);
        _staged.Add(model);
        _context.AuditEvents.Add(model);
    }

    public void DiscardStaged()
    {
        foreach (var staged in _staged)
        {
            var entry = _context.Entry(staged);
            if (entry.State == EntityState.Added)
            {
                entry.State = EntityState.Detached;
            }
        }

        _staged.Clear();
    }

    public async Task AppendBestEffortAsync(AuditEventDraft draft, CancellationToken cancellationToken)
    {
        if (HasPendingNonAuditChanges())
        {
            _logger.LogError(
                "Best-effort audit append for {Action} was skipped because unrelated changes are pending",
                draft.Action);
            return;
        }

        var model = Create(draft);
        try
        {
            _context.AuditEvents.Add(model);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            // Detach so the failed row cannot ride along on an unrelated later save.
            _context.Entry(model).State = EntityState.Detached;
            _logger.LogError(exception,
                "Best-effort audit append failed for {Action} on {TargetType} {TargetId}",
                draft.Action, draft.TargetType, draft.TargetId);
        }
    }

    public async Task AppendRequiredAsync(AuditEventDraft draft, CancellationToken cancellationToken)
    {
        if (HasPendingNonAuditChanges())
        {
            throw new InvalidOperationException(
                "Immediate required audit cannot run while unrelated changes are pending. " +
                "Use StageMandatory so the audit joins the caller's unit of work.");
        }

        var model = Create(draft);
        try
        {
            _context.AuditEvents.Add(model);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Detach so the failed row cannot ride along on an unrelated later save;
            // the failure itself must surface — the gated operation may not proceed.
            _context.Entry(model).State = EntityState.Detached;
            throw;
        }
    }

    private bool HasPendingNonAuditChanges()
    {
        return _context.ChangeTracker.Entries()
            .Any(entry => entry.Entity is not AuditEventModel &&
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
    }

    private AuditEventModel Create(AuditEventDraft draft)
    {
        var scope = _scopeState.IsInitialized ? _scopeAccessor.Current : null;
        return AuditEventFactory.Create(
            draft,
            scope,
            _actorContext.OverrideActor,
            DateTime.UtcNow,
            Activity.Current?.TraceId.ToString());
    }
}
