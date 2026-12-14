using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.ServiceCommands.DeleteService
{
    public class DeleteServiceCommandHandler : IRequestHandler<DeleteServiceCommand, OperationResult>
    {
        private readonly IServiceRepository _serviceRepository;
        private readonly ICatalogAuthorizationService _authorization;

        public DeleteServiceCommandHandler(
            IServiceRepository serviceRepository,
            ICatalogAuthorizationService authorization)
        {
            _serviceRepository = serviceRepository;
            _authorization = authorization;
        }

        public async Task<OperationResult> Handle(DeleteServiceCommand request, CancellationToken cancellationToken)
        {
            _authorization.EnsureCanManageCatalog();
            return await _serviceRepository.DeleteServiceAsync(request.ServiceId);
        }
    }
}
