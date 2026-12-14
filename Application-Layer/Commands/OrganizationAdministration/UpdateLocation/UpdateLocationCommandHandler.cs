using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.UpdateLocation;

public sealed class UpdateLocationCommandHandler
    : IRequestHandler<UpdateLocationCommand, OperationResult<ManagedLocationDTO>>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;

    public UpdateLocationCommandHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization,
        IAuditEventWriter audit)
    {
        _repository = repository;
        _authorization = authorization;
        _audit = audit;
    }

    public async Task<OperationResult<ManagedLocationDTO>> Handle(
        UpdateLocationCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        var location = await _repository.GetLocationAsync(
            request.LocationId, cancellationToken);
        if (location is null)
            return OperationResult<ManagedLocationDTO>.Failure(
                "Location not found.", OperationFailureType.NotFound);

        if (request.IsPublic)
        {
            var readiness = await _repository.GetLocationReadinessAsync(
                request.LocationId, cancellationToken);
            if (readiness is null)
                return OperationResult<ManagedLocationDTO>.Failure(
                    "Location not found.", OperationFailureType.NotFound);
            if (!readiness.IsBookingReady)
                return OperationResult<ManagedLocationDTO>.Failure(
                    "Location must be booking-ready before it can be public.",
                    OperationFailureType.Validation);
        }

        // Adressen ändras bara när administratören uttryckligen skickar en ny.
        // En namnändring får aldrig flytta en länk kliniken redan delat.
        if (!string.IsNullOrWhiteSpace(request.Slug))
        {
            var slug = request.Slug.Trim().ToLowerInvariant();
            if (slug != location.Slug &&
                await _repository.LocationSlugExistsAsync(slug, cancellationToken))
            {
                return OperationResult<ManagedLocationDTO>.Failure(
                    LocationSlug.TakenMessage,
                    OperationFailureType.Conflict);
            }

            location.Slug = slug;
        }

        location.Name = request.Name.Trim();
        location.TimeZoneId = request.TimeZoneId.Trim();
        location.AddressLine1 = request.AddressLine1.Trim();
        location.AddressLine2 = Normalize(request.AddressLine2);
        location.PostalCode = request.PostalCode.Trim();
        location.City = request.City.Trim();
        location.CountryCode = request.CountryCode.Trim().ToUpperInvariant();
        location.ContactEmail = Normalize(request.ContactEmail)?.ToLowerInvariant();
        location.ContactPhone = Normalize(request.ContactPhone);
        location.VisitInstructions = Normalize(request.VisitInstructions);
        location.IsPublic = request.IsPublic;

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.LocationUpdated,
            AuditTargetTypes.Location,
            location.Id.ToString(),
            AuditOutcome.Success));
        await _repository.SaveLocationAsync(location, cancellationToken);
        var employeeCount = (await _repository.GetLocationsAsync(cancellationToken))
            .Single(item => item.Id == location.Id)
            .EmployeeCount;
        return OperationResult<ManagedLocationDTO>.Success(new ManagedLocationDTO(
            location.Id,
            location.Name,
            location.Slug,
            location.TimeZoneId,
            location.AddressLine1,
            location.AddressLine2,
            location.PostalCode,
            location.City,
            location.CountryCode,
            location.ContactEmail,
            location.ContactPhone,
            location.VisitInstructions,
            location.IsPublic,
            location.IsDefault,
            location.IsActive,
            employeeCount));
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
