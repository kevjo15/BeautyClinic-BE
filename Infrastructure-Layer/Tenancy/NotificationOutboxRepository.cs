using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

internal sealed class NotificationOutboxRepository : INotificationOutboxRepository
{
    private const int MaxErrorLength = 300;

    private readonly ElsaBeautyDbContext _database;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public NotificationOutboxRepository(
        ElsaBeautyDbContext database,
        IBusinessScopeAccessor scopeAccessor)
    {
        _database = database;
        _scopeAccessor = scopeAccessor;
    }

    public void StageForBooking(string kind, BookingModel booking, DateTime nowUtc, TimeSpan? firstDelay = null)
    {
        var scope = _scopeAccessor.Current;
        if (booking.TenantId != scope.TenantId || booking.OrganizationId != scope.OrganizationId || booking.LocationId == Guid.Empty)
            throw new BusinessAccessDeniedException("Outbox booking ownership is inconsistent.");
        _database.NotificationOutbox.Add(new NotificationOutboxModel
        {
            Id = Guid.NewGuid(), TenantId = booking.TenantId, OrganizationId = booking.OrganizationId,
            LocationId = booking.LocationId, BookingId = booking.Id, Kind = kind, CreatedAtUtc = nowUtc,
            AvailableAtUtc = nowUtc.Add(firstDelay ?? OutboxRetryPolicy.DelayBeforeAttempt(0))
        });
    }

    public async Task MarkReminderGenerationSentAsync(Guid bookingId, DateTime generationUtc, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await Scoped().Where(row => row.BookingId == bookingId && row.Kind == OutboxMessageKind.BookingReminder &&
                row.CreatedAtUtc == generationUtc && row.SentAtUtc == null && row.AbandonedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SentAtUtc, nowUtc), cancellationToken);
    }

    public async Task MarkSentForBookingAsync(string kind, BookingModel booking, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var scope = _scopeAccessor.Current;
        if (booking.TenantId != scope.TenantId || booking.OrganizationId != scope.OrganizationId)
            throw new BusinessAccessDeniedException("Outbox booking ownership is inconsistent.");
        await _database.NotificationOutbox.Where(row => row.TenantId == scope.TenantId &&
            row.OrganizationId == scope.OrganizationId && row.LocationId == booking.LocationId &&
            row.BookingId == booking.Id && row.Kind == kind && row.SentAtUtc == null && row.AbandonedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SentAtUtc, nowUtc), cancellationToken);
    }

    public async Task EnqueueAsync(
        string kind,
        Guid bookingId,
        DateTime nowUtc,
        TimeSpan? firstDelay = null,
        CancellationToken cancellationToken = default)
    {
        var scope = _scopeAccessor.Current;

        _database.NotificationOutbox.Add(new NotificationOutboxModel
        {
            Id = Guid.NewGuid(),
            TenantId = scope.TenantId,
            OrganizationId = scope.OrganizationId,
            LocationId = scope.LocationId,
            Kind = kind,
            BookingId = bookingId,
            CreatedAtUtc = nowUtc,
            // Första omförsöket väntar lite: misslyckandet skedde nyss, och
            // leverantören är sannolikt fortfarande otillgänglig.
            AvailableAtUtc = nowUtc.Add(firstDelay ?? OutboxRetryPolicy.DelayBeforeAttempt(0)),
            AttemptCount = 0,
        });

        await _database.SaveChangesAsync(cancellationToken);
    }

    public Task<List<NotificationOutboxModel>> GetDueAsync(
        DateTime nowUtc,
        int limit,
        CancellationToken cancellationToken = default)
    {
        return Scoped()
            .Where(row =>
                row.SentAtUtc == null &&
                row.AbandonedAtUtc == null &&
                row.AvailableAtUtc <= nowUtc)
            .OrderBy(row => row.AvailableAtUtc)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task MarkSentAsync(
        Guid id,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var row = await Scoped().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (row is null)
        {
            return;
        }

        row.SentAtUtc = nowUtc;
        row.AttemptCount++;
        row.LastError = null;
        await _database.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkSentByBookingAsync(
        string kind,
        Guid bookingId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = await Scoped()
            .Where(item =>
                item.Kind == kind &&
                item.BookingId == bookingId &&
                item.SentAtUtc == null &&
                item.AbandonedAtUtc == null)
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return;
        }

        foreach (var row in rows)
        {
            row.SentAtUtc = nowUtc;
        }

        await _database.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkAttemptFailedAsync(
        Guid id,
        DateTime nowUtc,
        string? error,
        CancellationToken cancellationToken = default)
    {
        var row = await Scoped().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (row is null)
        {
            return;
        }

        row.AttemptCount++;
        row.LastError = Truncate(error);

        if (row.AttemptCount >= OutboxRetryPolicy.MaxAttempts)
        {
            row.AbandonedAtUtc = nowUtc;
        }
        else
        {
            row.AvailableAtUtc = nowUtc.Add(
                OutboxRetryPolicy.DelayBeforeAttempt(row.AttemptCount));
        }

        await _database.SaveChangesAsync(cancellationToken);
    }

    private IQueryable<NotificationOutboxModel> Scoped()
    {
        var scope = _scopeAccessor.Current;
        return _database.NotificationOutbox.Where(row =>
            row.TenantId == scope.TenantId &&
            row.OrganizationId == scope.OrganizationId &&
            row.LocationId == scope.LocationId);
    }

    private static string? Truncate(string? error) =>
        string.IsNullOrWhiteSpace(error)
            ? null
            : error[..Math.Min(error.Length, MaxErrorLength)];
}
