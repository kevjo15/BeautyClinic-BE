using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

public sealed class BookingAuthorizationService : IBookingAuthorizationService
{
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public BookingAuthorizationService(IBusinessScopeAccessor scopeAccessor)
    {
        _scopeAccessor = scopeAccessor;
    }

    public void EnsureCanManageBookings()
    {
        var scope = _scopeAccessor.Current;
        var canManage = scope.TenantRole is TenantMembershipRole.Owner
            or TenantMembershipRole.Administrator
            || scope.OrganizationRole == OrganizationMembershipRole.Administrator
            || scope.LocationRole == LocationMembershipRole.Employee;

        if (!canManage)
        {
            throw new BusinessAccessDeniedException(
                "An active booking-management membership is required for this location.");
        }
    }

    /// <summary>
    /// Dagens besök är arbetsvyn för den som står i salongen, inte en
    /// chefsfunktion. Den flyttar ett besök mellan bokad, anlänt, pågår och
    /// klar och rör inga pengar. I en salong med en enda behandlare är hon den
    /// som möter kunden och utför behandlingen — utan åtkomst blir vyn
    /// oanvändbar för henne, och kliniken tappar den enda plats där dagen syns
    /// samlad. En felmarkering går dessutom att backa och står i loggen.
    /// </summary>
    public void EnsureCanOperateReception()
    {
        var scope = _scopeAccessor.Current;
        var canOperate = scope.TenantRole is TenantMembershipRole.Owner
            or TenantMembershipRole.Administrator
            || scope.OrganizationRole == OrganizationMembershipRole.Administrator
            || scope.LocationRole == LocationMembershipRole.Employee;

        if (!canOperate)
        {
            throw new BusinessAccessDeniedException(
                "An active membership at this location is required.");
        }
    }

    /// <summary>
    /// Vem som får utföra vilken behandling är ett klinikbeslut, inte något
    /// den enskilde avgör om sig själv. Behörigheten ligger därför på
    /// kliniknivå.
    /// </summary>
    public void EnsureCanManageEligibility(string targetEmployeeId)
    {
        var scope = _scopeAccessor.Current;
        var canManage = scope.TenantRole is TenantMembershipRole.Owner
            or TenantMembershipRole.Administrator
            || scope.OrganizationRole == OrganizationMembershipRole.Administrator;

        if (!canManage)
        {
            throw new BusinessAccessDeniedException(
                "An active clinic administrator membership is required.");
        }
    }

    public void EnsureCanManageSchedule(string employeeId)
    {
        var scope = _scopeAccessor.Current;
        var canManage = scope.TenantRole is TenantMembershipRole.Owner
            or TenantMembershipRole.Administrator
            || scope.OrganizationRole == OrganizationMembershipRole.Administrator
            || scope.LocationRole == LocationMembershipRole.Employee
                && string.Equals(scope.UserId, employeeId, StringComparison.Ordinal);

        if (!canManage)
        {
            throw new BusinessAccessDeniedException(
                "An active clinic administrator or own employee membership is required.");
        }
    }

    public void EnsureCanViewAbsence(string employeeId)
    {
        var scope = _scopeAccessor.Current;
        var canView = scope.TenantRole is TenantMembershipRole.Owner
            or TenantMembershipRole.Administrator
            || scope.OrganizationRole == OrganizationMembershipRole.Administrator
            || scope.LocationRole == LocationMembershipRole.Employee
                && string.Equals(scope.UserId, employeeId, StringComparison.Ordinal);

        if (!canView)
        {
            throw new BusinessAccessDeniedException(
                "An active clinic administrator or own employee membership is required.");
        }
    }
}
