using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.CreateLocation;

public sealed class CreateLocationCommandHandler
    : IRequestHandler<CreateLocationCommand, OperationResult<ManagedLocationDTO>>
{
    private readonly IOrganizationAdministrationRepository _repository;
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly IBusinessContextReader _contextReader;
    private readonly IAuditEventWriter _audit;

    public CreateLocationCommandHandler(
        IOrganizationAdministrationRepository repository,
        IOrganizationAdministrationAuthorizationService authorization,
        IBusinessScopeAccessor scopeAccessor,
        IBusinessContextReader contextReader,
        IAuditEventWriter audit)
    {
        _repository = repository;
        _authorization = authorization;
        _scopeAccessor = scopeAccessor;
        _contextReader = contextReader;
        _audit = audit;
    }

    public async Task<OperationResult<ManagedLocationDTO>> Handle(
        CreateLocationCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();
        var scope = _scopeAccessor.Current;
        var hierarchy = await _contextReader.GetActiveHierarchyAsync(
            new BusinessScopeCoordinates(scope.TenantId, scope.OrganizationId, scope.LocationId),
            cancellationToken);
        if (hierarchy == null)
        {
            throw new BusinessScopeUnavailableException("The active hierarchy no longer exists.");
        }

        var id = Guid.NewGuid();

        // Skrev administratören en adress är den hennes val och ska avvisas om
        // den är upptagen. Utelämnade hon den härleds en läsbar adress ur namnet
        // med räknande suffix — hon kan inte rätta ett fel hon inte orsakat.
        string slug;
        if (string.IsNullOrWhiteSpace(request.Slug))
        {
            slug = await LocationSlug.ReserveAsync(
                request.Name,
                _repository.LocationSlugExistsAsync,
                cancellationToken);
        }
        else
        {
            slug = request.Slug.Trim().ToLowerInvariant();
            if (await _repository.LocationSlugExistsAsync(slug, cancellationToken))
            {
                return OperationResult<ManagedLocationDTO>.Failure(
                    LocationSlug.TakenMessage,
                    OperationFailureType.Conflict);
            }
        }

        var location = new LocationModel
        {
            Id = id,
            TenantId = scope.TenantId,
            OrganizationId = scope.OrganizationId,
            Name = request.Name.Trim(),
            Slug = slug,
            TimeZoneId = request.TimeZoneId.Trim(),
            AddressLine1 = request.AddressLine1.Trim(),
            AddressLine2 = Normalize(request.AddressLine2),
            PostalCode = request.PostalCode.Trim(),
            City = request.City.Trim(),
            CountryCode = request.CountryCode.Trim().ToUpperInvariant(),
            ContactEmail = Normalize(request.ContactEmail)?.ToLowerInvariant(),
            ContactPhone = Normalize(request.ContactPhone),
            VisitInstructions = Normalize(request.VisitInstructions),
            IsPublic = false,
            IsDefault = false,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.LocationCreated,
            AuditTargetTypes.Location,
            id.ToString(),
            AuditOutcome.Success));
        await _repository.AddLocationAsync(location, cancellationToken);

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
            0));
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

}
