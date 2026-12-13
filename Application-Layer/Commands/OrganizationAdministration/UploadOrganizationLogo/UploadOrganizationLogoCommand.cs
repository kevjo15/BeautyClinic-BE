using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.UploadOrganizationLogo;

public sealed record UploadOrganizationLogoCommand(FileUploadRequest File)
    : IRequest<OperationResult<OrganizationProfileDTO>>;
