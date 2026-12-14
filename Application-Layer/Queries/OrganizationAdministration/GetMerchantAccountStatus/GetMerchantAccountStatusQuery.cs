using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.OrganizationAdministration.GetMerchantAccountStatus;

public sealed record GetMerchantAccountStatusQuery
    : IRequest<OperationResult<MerchantAccountStatusDTO>>;

/// <summary>
/// Klinikens betalningsstatus för admin. Läser bara det vi sparat — Stripe
/// frågas om via den uttryckliga uppdateringen, så en vanlig sidladdning inte
/// blir beroende av att Stripe svarar.
/// </summary>
public sealed class GetMerchantAccountStatusQueryHandler
    : IRequestHandler<GetMerchantAccountStatusQuery, OperationResult<MerchantAccountStatusDTO>>
{
    private readonly IOrganizationAdministrationAuthorizationService _authorization;
    private readonly IMerchantAccountRepository _merchantAccounts;

    public GetMerchantAccountStatusQueryHandler(
        IOrganizationAdministrationAuthorizationService authorization,
        IMerchantAccountRepository merchantAccounts)
    {
        _authorization = authorization;
        _merchantAccounts = merchantAccounts;
    }

    public async Task<OperationResult<MerchantAccountStatusDTO>> Handle(
        GetMerchantAccountStatusQuery request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanManageOrganization();

        return OperationResult<MerchantAccountStatusDTO>.Success(
            MerchantAccountProjection.ToStatus(
                await _merchantAccounts.GetForCurrentOrganizationAsync()));
    }
}
