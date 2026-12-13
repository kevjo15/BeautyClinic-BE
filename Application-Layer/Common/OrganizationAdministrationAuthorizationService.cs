using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

public sealed class OrganizationAdministrationAuthorizationService
    : IOrganizationAdministrationAuthorizationService
{
    private readonly IBusinessScopeAccessor _scopeAccessor;

    public OrganizationAdministrationAuthorizationService(IBusinessScopeAccessor scopeAccessor)
    {
        _scopeAccessor = scopeAccessor;
    }

    public void EnsureCanManageOrganization()
    {
        var scope = _scopeAccessor.Current;
        var canManage = scope.TenantRole is TenantMembershipRole.Owner
            or TenantMembershipRole.Administrator
            || scope.OrganizationRole == OrganizationMembershipRole.Administrator;

        if (!canManage)
        {
            throw new BusinessAccessDeniedException(
                "An active tenant or organization administrator membership is required.");
        }
    }
}
