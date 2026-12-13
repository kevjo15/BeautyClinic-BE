namespace Application_Layer.DTOs;

public sealed record ManagedLocationDTO(
    Guid Id,
    string Name,
    string Slug,
    string TimeZoneId,
    string? AddressLine1,
    string? AddressLine2,
    string? PostalCode,
    string? City,
    string? CountryCode,
    string? ContactEmail,
    string? ContactPhone,
    string? VisitInstructions,
    bool IsPublic,
    bool IsDefault,
    bool IsActive,
    int EmployeeCount);

public sealed record OrganizationProfileDTO(
    string Name,
    string Slug,
    string? LogoUrl,
    string PrimaryColor,
    string AccentColor,
    string? ContactEmail,
    string? ContactPhone);

public sealed record PublicLocationDTO(
    Guid Id,
    string Name,
    string Slug,
    string TimeZoneId,
    string AddressLine1,
    string? AddressLine2,
    string PostalCode,
    string City,
    string CountryCode,
    string? ContactEmail,
    string? ContactPhone,
    string? VisitInstructions);

public sealed record PublicOrganizationProfileDTO(
    string Name,
    string Slug,
    string? LogoUrl,
    string PrimaryColor,
    string AccentColor,
    string? ContactEmail,
    string? ContactPhone,
    IReadOnlyList<PublicLocationDTO> Locations);

public sealed record StaffLocationAssignmentDTO(
    Guid LocationId,
    string LocationName);

public sealed record OrganizationStaffMemberDTO(
    string UserId,
    string FirstName,
    string LastName,
    string Email,
    IReadOnlyList<StaffLocationAssignmentDTO> Locations);

public sealed record StaffInvitationResultDTO(bool EmailSent);

public sealed record LocationReadinessDTO(
    Guid LocationId,
    string LocationName,
    int ActiveServiceCount,
    int AssignedEmployeeCount,
    int EligibleEmployeeCount,
    int ScheduledEmployeeCount,
    int BookableEmployeeCount,
    bool IsBookingReady,
    IReadOnlyList<string> MissingRequirements);
