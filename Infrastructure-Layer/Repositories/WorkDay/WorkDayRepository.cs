using System.Data;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Repositories.WorkDay;

public class WorkDayRepository : IEmployeeWorkDayRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly ILocationStaffRepository _locationStaff;

    public WorkDayRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor,
        ILocationStaffRepository locationStaff)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
        _locationStaff = locationStaff;
    }

    public async Task<List<EmployeeWorkDayModel>> GetByEmployeeAndRangeAsync(string employeeId, DateOnly from, DateOnly to)
    {
        if (!await _locationStaff.IsActiveEmployeeAsync(employeeId))
        {
            return [];
        }

        // Platsfiltret MÅSTE vara kvar här. Metoden används av
        // WorkingTimeService och tillgängliga tider, så den svarar på frågan
        // "arbetar hon här den här tiden". Utan filtret hade en arbetsdag på en
        // annan salong räknats som arbetstid här, och båda salongerna kunnat
        // boka samma person. För schemavyn finns
        // GetAcrossLocationsForSchedulingAsync i stället.
        var scope = _scopeAccessor.Current;
        return await _context.EmployeeWorkDays.AsNoTracking()
            .Where(workDay =>
                workDay.TenantId == scope.TenantId &&
                workDay.OrganizationId == scope.OrganizationId &&
                workDay.LocationId == scope.LocationId &&
                workDay.EmployeeId == employeeId &&
                workDay.Date >= from &&
                workDay.Date <= to)
            .ToListAsync();
    }

    /// <summary>
    /// Personens dagar i intervallet, oavsett salong. Bara för schemaläggning.
    ///
    /// Unikindexet på (EmployeeId, Date) säger att hon har högst en arbetsdag
    /// per datum. En platsfiltrerad schemavy visade därför noll dagar för någon
    /// som faktiskt var schemalagd på en annan salong — och nästa fyllning
    /// kraschade mot indexet. Den som schemalägger måste se sanningen.
    /// </summary>
    public async Task<List<ScheduledWorkDay>> GetAcrossLocationsForSchedulingAsync(
        string employeeId,
        DateOnly from,
        DateOnly to)
    {
        if (!await _locationStaff.IsActiveEmployeeAsync(employeeId))
        {
            return [];
        }

        // Salongens namn följer med. Utan det ser en dag på en annan salong ut
        // som en dag här, och den som schemalägger flyttar den utan att veta om
        // det. Namnet hämtas inom organisationens scope, aldrig utanför.
        var scope = _scopeAccessor.Current;
        var rows = await _context.EmployeeWorkDays
            .Where(workDay =>
                workDay.TenantId == scope.TenantId &&
                workDay.OrganizationId == scope.OrganizationId &&
                workDay.EmployeeId == employeeId &&
                workDay.Date >= from &&
                workDay.Date <= to)
            .Join(
                _context.Locations.Where(location =>
                    location.TenantId == scope.TenantId &&
                    location.OrganizationId == scope.OrganizationId),
                workDay => workDay.LocationId,
                location => location.Id,
                (workDay, location) => new { Day = workDay, location.Name })
            .ToListAsync();

        return rows
            .Select(row => new ScheduledWorkDay(
                row.Day,
                row.Name,
                row.Day.LocationId == scope.LocationId))
            .ToList();
    }

    public async Task SetWorkDaysForRangeAsync(string employeeId, DateOnly from, DateOnly to, List<EmployeeWorkDayModel> workDays)
    {
        if (!await _locationStaff.IsActiveEmployeeAsync(employeeId))
        {
            throw new KeyNotFoundException("Employee was not found in the active location.");
        }

        // Ersättningen gäller personens dagar i intervallet, oavsett vilken
        // salong de låg på. Att bara ta bort den aktiva platsens rader lämnade
        // kvar en rad för samma datum på en annan salong, och tillägget bröt
        // mot unikindexet. Att schemalägga någon här flyttar alltså dagen hit —
        // vilket är vad "hon arbetar här den dagen" betyder.
        var scope = _scopeAccessor.Current;
        await using var transaction = _context.Database.CurrentTransaction is null
            ? await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable)
            : null;
        var existing = await _context.EmployeeWorkDays
            .Where(workDay =>
                workDay.TenantId == scope.TenantId &&
                workDay.OrganizationId == scope.OrganizationId &&
                workDay.EmployeeId == employeeId &&
                workDay.Date >= from &&
                workDay.Date <= to)
            .ToListAsync();

        var fromTime = from.ToDateTime(TimeOnly.MinValue);
        var untilTime = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        if (await _context.Bookings.AnyAsync(booking =>
            booking.TenantId == scope.TenantId && booking.OrganizationId == scope.OrganizationId &&
            booking.LocationId != scope.LocationId && booking.EmployeeId == employeeId &&
            booking.Status != BookingStatus.Cancelled && booking.Status != BookingStatus.NoShow &&
            booking.Status != BookingStatus.Completed && booking.EndTime > Domain_Layer.Common.SwedishTime.Now &&
            booking.StartTime >= fromTime && booking.StartTime < untilTime))
            throw new BusinessConflictException(
                "Medarbetaren har bokade besök på en annan salong under perioden. Hantera dem innan arbetsdagarna flyttas.");

        foreach (var workDay in workDays)
        {
            workDay.EmployeeId = employeeId;
            workDay.TenantId = scope.TenantId;
            workDay.OrganizationId = scope.OrganizationId;
            workDay.LocationId = scope.LocationId;
        }

        _context.EmployeeWorkDays.RemoveRange(existing);
        await _context.EmployeeWorkDays.AddRangeAsync(workDays);
        await _context.SaveChangesAsync();
        if (transaction is not null) await transaction.CommitAsync();
    }
}
