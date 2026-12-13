namespace Application_Layer.Interfaces;

public interface IOrganizationAdministrationAuthorizationService
{
    void EnsureCanManageOrganization();
}
