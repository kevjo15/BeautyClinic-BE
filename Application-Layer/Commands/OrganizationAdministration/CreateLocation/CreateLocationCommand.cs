using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.CreateLocation;

/// <param name="Slug">
/// Platsens publika adress. Utelämnas den härleds den ur namnet; skickas den
/// med är den administratörens eget val och valideras därefter.
/// </param>
public sealed record CreateLocationCommand(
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
    string? VisitInstructions)
    : IRequest<OperationResult<ManagedLocationDTO>>;
