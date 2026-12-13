using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Repositories.Schedule
{
    public class ScheduleRepository : IEmployeeScheduleRepository
    {
        private readonly ElsaBeautyDbContext _context;
        private readonly IBusinessScopeAccessor _scopeAccessor;
        private readonly ILocationStaffRepository _locationStaff;

        public ScheduleRepository(
            ElsaBeautyDbContext context,
            IBusinessScopeAccessor scopeAccessor,
            ILocationStaffRepository locationStaff)
        {
            _context = context;
            _scopeAccessor = scopeAccessor;
            _locationStaff = locationStaff;
        }

        public async Task<List<EmployeeScheduleModel>> GetByEmployeeIdAsync(string employeeId)
        {
            if (!await _locationStaff.IsActiveEmployeeAsync(employeeId))
            {
                return [];
            }

            var scope = _scopeAccessor.Current;
            return await _context.EmployeeSchedules
                .Where(schedule =>
                    schedule.TenantId == scope.TenantId &&
                    schedule.OrganizationId == scope.OrganizationId &&
                    schedule.LocationId == scope.LocationId &&
                    schedule.EmployeeId == employeeId)
                .ToListAsync();
        }

        public async Task SetScheduleAsync(string employeeId, List<EmployeeScheduleModel> schedule)
        {
            if (!await _locationStaff.IsActiveEmployeeAsync(employeeId))
            {
                throw new KeyNotFoundException("Employee was not found in the active location.");
            }

            var scope = _scopeAccessor.Current;
            var existing = await _context.EmployeeSchedules
                .Where(item =>
                    item.TenantId == scope.TenantId &&
                    item.OrganizationId == scope.OrganizationId &&
                    item.LocationId == scope.LocationId &&
                    item.EmployeeId == employeeId)
                .ToListAsync();

            foreach (var item in schedule)
            {
                item.EmployeeId = employeeId;
                item.TenantId = scope.TenantId;
                item.OrganizationId = scope.OrganizationId;
                item.LocationId = scope.LocationId;
            }

            _context.EmployeeSchedules.RemoveRange(existing);
            await _context.EmployeeSchedules.AddRangeAsync(schedule);
            await _context.SaveChangesAsync();
        }
    }
}
