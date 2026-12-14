using Application_Layer.Commands.AbsenceCommands.RemoveEmployeeAbsence;
using Application_Layer.Commands.AbsenceCommands.SetEmployeeAbsence;
using Application_Layer.Queries.AbsenceQueries.GetEmployeeAbsences;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API_Layer.Controllers;

/// <summary>
/// Heldagsfrånvaro (ADR 0013). Transportgrinden speglar schema-endpointsen;
/// den verkliga auktoriseringen (admins/Location Manager/egen frånvaro) ligger
/// i handlers via scopade medlemskap. Ingen orsak tas emot eller lagras.
/// </summary>
[Route("api/absences")]
[ApiController]
[Authorize(Roles = "Admin,Employee")]
public class AbsenceController : BaseApiController
{
    private readonly IMediator _mediator;

    public AbsenceController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpGet("{employeeId}")]
    public async Task<ActionResult<List<EmployeeAbsenceDTO>>> GetAbsences(string employeeId)
    {
        return Ok(await _mediator.Send(new GetEmployeeAbsencesQuery(employeeId)));
    }

    [HttpPost("{employeeId}")]
    public async Task<IActionResult> SetAbsence(string employeeId, [FromBody] SetAbsenceRequest request)
    {
        var result = await _mediator.Send(new SetEmployeeAbsenceCommand(
            employeeId, request.From, request.To));
        return HandleResult(result);
    }

    [HttpDelete("{employeeId}/{absenceId}")]
    public async Task<IActionResult> RemoveAbsence(string employeeId, Guid absenceId)
    {
        var result = await _mediator.Send(new RemoveEmployeeAbsenceCommand(employeeId, absenceId));
        return HandleResult(result);
    }
}

public sealed class SetAbsenceRequest
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}
