using Application_Layer.Common;

namespace Application_Layer.Interfaces;

public interface IBusinessScopeDirectory
{
    Task<IReadOnlyList<BusinessScopeCoordinates>> GetActiveLocationScopesAsync(
        CancellationToken cancellationToken = default);
}
