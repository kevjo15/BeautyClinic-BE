using Application_Layer.DTOs;
using Application_Layer.Queries.OrganizationAdministration.GetPublicOrganizationProfile;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API_Layer.Controllers;

[Route("api/public/tenants/{tenantSlug}/organizations/{organizationSlug}/profile")]
[ApiController]
[AllowAnonymous]
public sealed class PublicBusinessProfileController : ControllerBase
{
    private readonly IMediator _mediator;

    public PublicBusinessProfileController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpGet]
    public async Task<ActionResult<PublicOrganizationProfileDTO>> Get(
        string tenantSlug,
        string organizationSlug,
        CancellationToken cancellationToken)
    {
        var profile = await _mediator.Send(
            new GetPublicOrganizationProfileQuery(tenantSlug, organizationSlug),
            cancellationToken);
        return profile is null ? NotFound() : Ok(profile);
    }
}
