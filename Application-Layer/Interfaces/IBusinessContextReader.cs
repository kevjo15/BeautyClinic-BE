using Application_Layer.Common;

namespace Application_Layer.Interfaces;

public interface IBusinessContextReader
{
    Task<BusinessHierarchySnapshot?> GetActiveHierarchyAsync(
        BusinessScopeCoordinates coordinates,
        CancellationToken cancellationToken = default);
}
