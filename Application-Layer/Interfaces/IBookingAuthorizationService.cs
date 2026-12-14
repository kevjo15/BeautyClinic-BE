namespace Application_Layer.Interfaces;

public interface IBookingAuthorizationService
{
    void EnsureCanManageBookings();
    void EnsureCanOperateReception();
    void EnsureCanManageSchedule(string employeeId);
    void EnsureCanViewAbsence(string employeeId);

    /// <summary>
    /// ADR 0012: tenant/organization-administratörer eller Location Manager får
    /// hantera eligibility. Location Manager får inte hantera sin egen; högre
    /// tenant-/organization-scope får göra det för att stödja Solo/Starter.
    /// </summary>
    void EnsureCanManageEligibility(string targetEmployeeId);
}
