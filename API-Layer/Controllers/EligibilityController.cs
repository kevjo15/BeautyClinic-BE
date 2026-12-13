using Application_Layer.Commands.EligibilityCommands.GrantServiceEligibility;
using Application_Layer.Commands.EligibilityCommands.RevokeServiceEligibility;
using Application_Layer.Queries.EligibilityQueries.GetEmployeeEligibility;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API_Layer.Controllers;

/// <summary>
/// Employee-service eligibility (ADR 0012). Transportgrinden speglar övriga
/// personaloperationer; den verkliga auktoriseringen (admin/Location Manager,
/// aldrig self-grant) ligger i handlers via scopade medlemskap.
/// </summary>
[Route("api/eligibility")]
[ApiController]
[Authorize(Roles = "Admin,Employee")]
public class EligibilityController : BaseApiController
{
    private readonly IMediator _mediator;

    public EligibilityController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpGet("{employeeId}")]
    public async Task<ActionResult<List<Guid>>> GetEligibleServices(string employeeId)
    {
        return Ok(await _mediator.Send(new GetEmployeeEligibilityQuery(employeeId)));
    }

    [HttpPut("{employeeId}/services/{serviceId}")]
    public async Task<IActionResult> Grant(string employeeId, Guid serviceId)
    {
        var result = await _mediator.Send(new GrantServiceEligibilityCommand(employeeId, serviceId));
        return HandleResult(result);
    }

    [HttpDelete("{employeeId}/services/{serviceId}")]
    public async Task<IActionResult> Revoke(string employeeId, Guid serviceId)
    {
        var result = await _mediator.Send(new RevokeServiceEligibilityCommand(employeeId, serviceId));
        return HandleResult(result);
    }
}
