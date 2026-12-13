using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.UpdateLocation;

/// <param name="Slug">
/// Platsens publika adress. Utelämnas den behålls den befintliga — en adress
/// kunden delat får aldrig ändras som bieffekt av en namnändring.
/// </param>
public sealed record UpdateLocationCommand(
    Guid LocationId,
    string Name,
    string? Slug,
    string TimeZoneId,
    string AddressLine1,
    string? AddressLine2,
    string PostalCode,
    string City,
    string CountryCode,
    string? ContactEmail,
    string? ContactPhone,
    string? VisitInstructions,
    bool IsPublic) : IRequest<OperationResult<ManagedLocationDTO>>;
