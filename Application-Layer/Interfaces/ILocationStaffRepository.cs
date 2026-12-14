using Domain_Layer.Models;

namespace Application_Layer.Interfaces;

public interface ILocationStaffRepository
{
    Task<bool> IsActiveEmployeeAsync(string userId);
    Task<List<UserModel>> GetActiveEmployeesAsync();
}
