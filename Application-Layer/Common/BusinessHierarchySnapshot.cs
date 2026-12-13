namespace Application_Layer.Common;

public sealed record BusinessHierarchySnapshot(
    Guid TenantId,
    string TenantName,
    string TenantSlug,
    Guid OrganizationId,
    string OrganizationName,
    string OrganizationSlug,
    Guid LocationId,
    string LocationName,
    string LocationSlug,
    string TimeZoneId);
