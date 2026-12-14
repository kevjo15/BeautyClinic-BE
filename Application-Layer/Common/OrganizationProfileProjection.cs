using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

public static class OrganizationProfileProjection
{
    public static async Task<OrganizationProfileDTO> ToAdminDtoAsync(
        OrganizationModel organization,
        IFileService files,
        CancellationToken cancellationToken)
    {
        var logoUrl = await ResolveLogoAsync(organization, files, cancellationToken);
        return new OrganizationProfileDTO(
            organization.Name,
            organization.Slug,
            logoUrl,
            organization.PrimaryColor,
            organization.AccentColor,
            organization.ContactEmail,
            organization.ContactPhone);
    }

    public static async Task<PublicOrganizationProfileDTO> ToPublicDtoAsync(
        OrganizationModel organization,
        IReadOnlyList<LocationModel> locations,
        IFileService files,
        CancellationToken cancellationToken)
    {
        var logoUrl = await ResolveLogoAsync(organization, files, cancellationToken);
        return new PublicOrganizationProfileDTO(
            organization.Name,
            organization.Slug,
            logoUrl,
            organization.PrimaryColor,
            organization.AccentColor,
            organization.ContactEmail,
            organization.ContactPhone,
            locations.Select(location => new PublicLocationDTO(
                location.Id,
                location.Name,
                location.Slug,
                location.TimeZoneId,
                location.AddressLine1!,
                location.AddressLine2,
                location.PostalCode!,
                location.City!,
                location.CountryCode!,
                location.ContactEmail,
                location.ContactPhone,
                location.VisitInstructions)).ToList());
    }

    private static Task<string?> ResolveLogoAsync(
        OrganizationModel organization,
        IFileService files,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(organization.LogoPath))
            return Task.FromResult<string?>(null);

        return ResolveOwnedLogoAsync(organization, files, cancellationToken);
    }

    private static async Task<string?> ResolveOwnedLogoAsync(
        OrganizationModel organization,
        IFileService files,
        CancellationToken cancellationToken) =>
        await files.GenerateOrganizationLogoReadUrlAsync(
            new OrganizationLogoOwner(organization.TenantId, organization.Id),
            organization.LogoPath!,
            cancellationToken);
}
