using MediatR;
using Application_Layer.DTOs;
using Domain_Layer.Common;

namespace Application_Layer.Commands.ServiceCommands.UploadServiceImage
{
    public sealed record UploadServiceImageCommand(Guid ServiceId, FileUploadRequest File)
        : IRequest<OperationResult<UploadServiceImageResult>>;

    public sealed record UploadServiceImageResult(string ImageBlobPath, string ImageSasUrl);
}
