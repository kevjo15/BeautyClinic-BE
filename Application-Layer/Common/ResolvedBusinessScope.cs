using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

public sealed record ResolvedBusinessScope(
    Guid TenantId,
    Guid OrganizationId,
    Guid LocationId,
    string? UserId,
    TenantMembershipRole? TenantRole,
    OrganizationMembershipRole? OrganizationRole,
    LocationMembershipRole? LocationRole)
{
    public bool HasStaffMembership =>
        TenantRole.HasValue || OrganizationRole.HasValue || LocationRole.HasValue;
}
