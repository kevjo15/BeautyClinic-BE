using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.UpdateOrganizationProfile;

/// <summary>
/// Ägarbeslut 2026-08-16: varumärkets färger ingår i den design studion levererar
/// och ändras inte av kliniken. Loggan gör den däremot — ett företag som byter
/// logga ska inte behöva beställa arbete för att ladda upp en fil.
///
/// Kolumnerna finns kvar och driver fortfarande utseendet; skillnaden är vem som
/// sätter dem. De togs ur kontraktet, inte bara ur formuläret, så att de inte går
/// att ändra via API:et heller.
/// </summary>
public sealed record UpdateOrganizationProfileCommand(
    string Name,
    string? ContactEmail,
    string? ContactPhone) : IRequest<OperationResult<OrganizationProfileDTO>>;
