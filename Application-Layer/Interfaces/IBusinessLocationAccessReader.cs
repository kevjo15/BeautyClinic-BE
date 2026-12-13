using Application_Layer.DTOs;

namespace Application_Layer.Interfaces;

public interface IBusinessLocationAccessReader
{
    Task<IReadOnlyList<BusinessLocationOptionDTO>> GetAccessibleLocationsAsync(
        Guid tenantId,
        Guid organizationId,
        string userId,
        CancellationToken cancellationToken = default);
}
