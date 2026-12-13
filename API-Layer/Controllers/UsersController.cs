using Application_Layer.Queries.UserQueries.GetEmployees;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API_Layer.Controllers;

[Route("api/users")]
[ApiController]
public class UsersController : BaseApiController
{
    private readonly IMediator _mediator;

    public UsersController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [Authorize]
    [HttpGet("employees")]
    public async Task<IActionResult> GetEmployees([FromQuery] Guid? serviceId = null)
    {
        var employees = await _mediator.Send(new GetEmployeesQuery
        {
            EligibleForServiceId = serviceId
        });
        return Ok(employees);
    }
}
