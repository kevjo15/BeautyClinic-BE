using Application_Layer.Common;
using MediatR;

namespace Application_Layer.Interfaces;

/// <summary>Dispatch only after authority over the target booking/payment is verified.</summary>
public interface IBusinessScopeDispatcher
{
    Task<T> SendAsync<T>(IRequest<T> request, BusinessScopeCoordinates coordinates,
        CancellationToken cancellationToken = default);
}
