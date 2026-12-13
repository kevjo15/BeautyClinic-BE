using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Commands.ServiceCommands.UploadServiceImage;

public sealed class UploadServiceImageHandler
    : IRequestHandler<UploadServiceImageCommand, OperationResult<UploadServiceImageResult>>
{
    private readonly IServiceRepository _repository;
    private readonly IFileService _files;
    private readonly ICatalogAuthorizationService _authorization;
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly ILogger<UploadServiceImageHandler> _logger;

    public UploadServiceImageHandler(
        IServiceRepository repository,
        IFileService files,
        ICatalogAuthorizationService authorization,
        IBusinessScopeAccessor scopeAccessor,
        ILogger<UploadServiceImageHandler> logger)
    {
        _repository = repository;
        _files = files;
        _authorization = authorization;
        _scopeAccessor = scopeAccessor;
        _logger = logger;
    }

    public async Task<OperationResult<UploadServiceImageResult>> Handle(
        UploadServiceImageCommand request,
        CancellationToken ct)
    {
        _authorization.EnsureCanManageCatalog();
        var service = await _repository.GetServiceByIdAsync(request.ServiceId);
        if (service is null)
            return OperationResult<UploadServiceImageResult>.Failure(
                "Service not found.",
                OperationFailureType.NotFound);

        var scope = _scopeAccessor.Current;
        if (service.TenantId != scope.TenantId || service.OrganizationId != scope.OrganizationId)
            throw new BusinessScopeUnavailableException("The scoped Service ownership is inconsistent.");

        var owner = new ServiceImageOwner(scope.TenantId, scope.OrganizationId, service.Id);
        var previousPath = service.ImageUrl;
        var (newPath, sasUrl) = await _files.UploadServiceImageAsync(owner, request.File, ct);

        service.ImageUrl = newPath;
        OperationResult<Domain_Layer.Models.ServiceModel> update;
        try
        {
            update = await _repository.UpdateServiceAsync(service);
        }
        catch
        {
            service.ImageUrl = previousPath;
            await TryDeleteAsync(owner, newPath, "new image after persistence exception", CancellationToken.None);
            throw;
        }
        if (!update.Successful)
        {
            service.ImageUrl = previousPath;
            await TryDeleteAsync(owner, newPath, "new image after persistence failure", CancellationToken.None);
            return OperationResult<UploadServiceImageResult>.Failure(
                update.Error ?? "Failed to save service image.",
                update.FailureType ?? OperationFailureType.Validation);
        }

        if (!string.IsNullOrWhiteSpace(previousPath) &&
            !string.Equals(previousPath, newPath, StringComparison.Ordinal) &&
            !OwnedFilePathPolicy.IsExternalUrl(previousPath))
        {
            await TryDeleteAsync(owner, previousPath, "previous image after replacement", CancellationToken.None);
        }

        return OperationResult<UploadServiceImageResult>.Success(
            new UploadServiceImageResult(newPath, sasUrl));
    }

    private async Task TryDeleteAsync(
        ServiceImageOwner owner,
        string path,
        string reason,
        CancellationToken ct)
    {
        try
        {
            await _files.DeleteServiceImageAsync(owner, path, ct);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not clean up {CleanupReason}", reason);
        }
    }
}
