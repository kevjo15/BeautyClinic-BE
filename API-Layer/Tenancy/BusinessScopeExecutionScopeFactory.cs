using Application_Layer.Common;
using Application_Layer.Interfaces;

namespace API_Layer.Tenancy;

public interface IBusinessScopeExecutionScopeFactory
{
    IServiceScope CreateScope(BusinessScopeCoordinates coordinates);
}

public sealed class BusinessScopeExecutionScopeFactory : IBusinessScopeExecutionScopeFactory
{
    private readonly IServiceScopeFactory _scopeFactory;

    public BusinessScopeExecutionScopeFactory(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public IServiceScope CreateScope(BusinessScopeCoordinates coordinates)
    {
        ArgumentNullException.ThrowIfNull(coordinates);

        var serviceScope = _scopeFactory.CreateScope();
        try
        {
            var initializer = serviceScope.ServiceProvider
                .GetRequiredService<IBusinessScopeInitializer>();
            initializer.Initialize(new ResolvedBusinessScope(
                coordinates.TenantId,
                coordinates.OrganizationId,
                coordinates.LocationId,
                UserId: null,
                TenantRole: null,
                OrganizationRole: null,
                LocationRole: null));
            return serviceScope;
        }
        catch
        {
            serviceScope.Dispose();
            throw;
        }
    }
}
