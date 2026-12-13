using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Tenancy;

public sealed class EmployeeAbsenceRepository : IEmployeeAbsenceRepository
{
    private readonly ElsaBeautyDbContext _context;
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public EmployeeAbsenceRepository(
        ElsaBeautyDbContext context,
        IBusinessScopeAccessor scopeAccessor)
    {
        _context = context;
        _scopeAccessor = scopeAccessor;
    }

    public async Task<List<EmployeeAbsenceModel>> GetByEmployeeAsync(string employeeId)
    {
        return await Scoped(_scopeAccessor.Current)
            .Where(absence => absence.EmployeeId == employeeId)
            .OrderBy(absence => absence.FromDate)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<bool> IsAbsentOnAsync(string employeeId, DateOnly date)
    {
        return await Scoped(_scopeAccessor.Current)
            .AnyAsync(absence =>
                absence.EmployeeId == employeeId &&
                absence.FromDate <= date &&
                absence.ToDate >= date);
    }

    public async Task<HashSet<DateOnly>> GetAbsentDatesAsync(string employeeId, DateOnly from, DateOnly to)
    {
        var overlapping = await Scoped(_scopeAccessor.Current)
            .Where(absence =>
                absence.EmployeeId == employeeId &&
                absence.FromDate <= to &&
                absence.ToDate >= from)
            .Select(absence => new { absence.FromDate, absence.ToDate })
            .ToListAsync();

        var dates = new HashSet<DateOnly>();
        foreach (var absence in overlapping)
        {
            var first = absence.FromDate < from ? from : absence.FromDate;
            var last = absence.ToDate > to ? to : absence.ToDate;
            for (var date = first; date <= last; date = date.AddDays(1))
            {
                dates.Add(date);
            }
        }

        return dates;
    }

    public async Task<bool> HasOverlapAsync(string employeeId, DateOnly from, DateOnly to)
    {
        return await Scoped(_scopeAccessor.Current)
            .AnyAsync(absence =>
                absence.EmployeeId == employeeId &&
                absence.FromDate <= to &&
                absence.ToDate >= from);
    }

    public async Task AddAsync(string employeeId, DateOnly from, DateOnly to)
    {
        var scope = _scopeAccessor.Current;
        _context.EmployeeAbsences.Add(new EmployeeAbsenceModel
        {
            Id = Guid.NewGuid(),
            TenantId = scope.TenantId,
            OrganizationId = scope.OrganizationId,
            LocationId = scope.LocationId,
            EmployeeId = employeeId,
            FromDate = from,
            ToDate = to,
            CreatedAt = DateTime.UtcNow,
        });
        await _context.SaveChangesAsync();
    }

    public async Task<EmployeeAbsenceModel?> FindAsync(string employeeId, Guid absenceId)
    {
        return await Scoped(_scopeAccessor.Current)
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == absenceId && item.EmployeeId == employeeId);
    }

    public async Task<bool> RemoveAsync(string employeeId, Guid absenceId)
    {
        var absence = await Scoped(_scopeAccessor.Current)
            .FirstOrDefaultAsync(item => item.Id == absenceId && item.EmployeeId == employeeId);
        if (absence == null)
        {
            return false;
        }

        _context.EmployeeAbsences.Remove(absence);
        await _context.SaveChangesAsync();
        return true;
    }

    private IQueryable<EmployeeAbsenceModel> Scoped(ResolvedBusinessScope scope) =>
        _context.EmployeeAbsences.Where(absence =>
            absence.TenantId == scope.TenantId &&
            absence.OrganizationId == scope.OrganizationId &&
            absence.LocationId == scope.LocationId);
}
