namespace Application_Layer.Common;

public sealed record BusinessScopeCoordinates(
    Guid TenantId,
    Guid OrganizationId,
    Guid LocationId);
