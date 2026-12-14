using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.ConnectMerchantAccount;

/// <summary>
/// ADR 0005: startar klinikens koppling till Stripe. Anropet bär inget om
/// kliniken — organisationen kommer från den server-resolvade scopen.
/// </summary>
public sealed record ConnectMerchantAccountCommand
    : IRequest<OperationResult<MerchantOnboardingLinkDTO>>;

/// <summary>Läser om Stripes bedömning efter att kliniken varit hos Stripe.</summary>
public sealed record RefreshMerchantAccountCommand
    : IRequest<OperationResult<MerchantAccountStatusDTO>>;
