namespace Application_Layer.DTOs;

public sealed record BusinessContextDTO(
    BusinessContextTenantDTO Tenant,
    BusinessContextOrganizationDTO Organization,
    BusinessContextLocationDTO Location,
    BusinessContextMembershipsDTO Memberships);

public sealed record BusinessContextTenantDTO(Guid Id, string Name, string Slug);

public sealed record BusinessContextOrganizationDTO(Guid Id, string Name, string Slug);

public sealed record BusinessContextLocationDTO(
    Guid Id,
    string Name,
    string Slug,
    string TimeZoneId);

public sealed record BusinessContextMembershipsDTO(
    string? TenantRole,
    string? OrganizationRole,
    string? LocationRole);

public sealed record BusinessLocationOptionDTO(
    Guid Id,
    string Name,
    string Slug,
    string TimeZoneId);
