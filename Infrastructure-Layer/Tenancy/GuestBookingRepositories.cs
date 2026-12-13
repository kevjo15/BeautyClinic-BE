using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

/// <summary>
/// ADR 0022. Scope stämplas av servern vid insert och begränsar varje uppslag;
/// ett sessions-ID från en annan organisation beter sig som ett okänt ID.
/// </summary>
internal sealed class GuestBookingSessionRepository : IGuestBookingSessionRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public GuestBookingSessionRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public async Task AddAsync(GuestBookingSessionModel session)
    {
        var scope = _scopeAccessor.Current;
        session.TenantId = scope.TenantId;
        session.OrganizationId = scope.OrganizationId;
        session.LocationId = scope.LocationId;
        await _context.GuestBookingSessions.AddAsync(session);
        await _context.SaveChangesAsync();
    }

    public Task<GuestBookingSessionModel?> GetByIdAsync(Guid id)
    {
        var scope = _scopeAccessor.Current;
        return _context.GuestBookingSessions
            .FirstOrDefaultAsync(session =>
                session.Id == id &&
                session.TenantId == scope.TenantId &&
                session.OrganizationId == scope.OrganizationId &&
                session.LocationId == scope.LocationId);
    }

    public async Task UpdateAsync(GuestBookingSessionModel session)
    {
        _context.GuestBookingSessions.Update(session);
        await _context.SaveChangesAsync();
    }
}

internal sealed class BookingManagementGrantRepository : IBookingManagementGrantRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public BookingManagementGrantRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public void Stage(BookingManagementGrantModel grant)
    {
        var scope = _scopeAccessor.Current;
        grant.TenantId = scope.TenantId;
        grant.OrganizationId = scope.OrganizationId;
        grant.LocationId = scope.LocationId;
        _context.BookingManagementGrants.Add(grant);
    }

    public void StageForBooking(BookingManagementGrantModel grant, BookingModel booking)
    {
        var scope = _scopeAccessor.Current;
        if (booking.TenantId != scope.TenantId || booking.OrganizationId != scope.OrganizationId || grant.BookingId != booking.Id)
            throw new Application_Layer.Common.BusinessAccessDeniedException("Management grant ownership is inconsistent.");
        grant.TenantId = booking.TenantId; grant.OrganizationId = booking.OrganizationId; grant.LocationId = booking.LocationId;
        _context.BookingManagementGrants.Add(grant);
    }

    public Task SaveStagedAsync(CancellationToken cancellationToken = default) =>
        _context.SaveChangesAsync(cancellationToken);

    public async Task<(BookingManagementGrantModel Grant, BookingModel Booking)?> FindActiveByTokenHashAsync(
        string tokenHash,
        DateTime nowUtc)
    {
        var scope = _scopeAccessor.Current;
        var grant = await _context.BookingManagementGrants.AsNoTracking()
            .FirstOrDefaultAsync(candidate =>
                candidate.TokenHash == tokenHash &&
                candidate.TenantId == scope.TenantId &&
                candidate.OrganizationId == scope.OrganizationId &&
                candidate.RevokedAtUtc == null &&
                candidate.ExpiresAtUtc > nowUtc);
        if (grant is null)
        {
            return null;
        }

        // Bokningen begränsas av samma scope: ett grant kan aldrig peka ut en
        // bokning i en annan organisation.
        var booking = await _context.Bookings.AsNoTracking()
            .Include(model => model.Service)
            .FirstOrDefaultAsync(model =>
                model.Id == grant.BookingId &&
                model.TenantId == grant.TenantId &&
                model.OrganizationId == grant.OrganizationId);

        return booking is null ? null : (grant, booking);
    }
}
