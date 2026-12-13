using Application_Layer.Mapping;
using API_Layer.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using MediatR;
using Application_Layer.Commands.BookingCommands.CreateBooking;
using Application_Layer.Commands.BookingCommands.ReconcilePaidBooking;
using Application_Layer.Commands.BookingCommands.UpdateBooking;
using Application_Layer.Commands.BookingCommands.CancelBooking;
using Application_Layer.Commands.BookingCommands.MarkBookingNoShow;
using Application_Layer.Commands.BookingCommands.AssignEmployee;
using Application_Layer.Commands.BookingCommands.SetReceptionWorkflowStatus;
using Application_Layer.Commands.ReceptionCommands.CreateCustomerRecord;
using Application_Layer.Commands.ReceptionCommands.CreateReceptionBooking;
using Application_Layer.Queries.BookingQueries.GetBookingById;
using Application_Layer.Queries.BookingQueries.GetAvailableTimeSlots;
using Application_Layer.Queries.BookingQueries.GetAllBookings;
using Application_Layer.Queries.BookingQueries.GetBookingsReport;
using Application_Layer.Queries.BookingQueries.GetEmployeeBookings;
using Application_Layer.Queries.BookingQueries.GetReceptionDay;
using Application_Layer.Queries.ReceptionQueries.SearchCustomerRecords;
using Application_Layer.Common;
using Application_Layer.DTOs;
using System.Text;

namespace API_Layer.Controllers
{
    [Route("api/bookings")]
    [ApiController]
    [Authorize]
    public class BookingController : BaseApiController
    {
        private readonly BookingRequestDispatcher _mediator;
        private readonly IApplicationMapper _mapper;

        public BookingController(BookingRequestDispatcher mediator, IApplicationMapper mapper)
        {
            _mediator = mediator;
            _mapper = mapper;
        }

        [HttpGet("report")]
        [Authorize(Roles = "Admin")]
        public async Task<ActionResult<BookingsReportDTO>> GetReport(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            var report = await _mediator.SendAsync(new GetBookingsReportQuery(from, to), ct);
            return Ok(report);
        }

        [HttpGet("report/csv")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> GetReportCsv(
            [FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            var report = await _mediator.SendAsync(new GetBookingsReportQuery(from, to, ForExport: true), ct);
            var csv = BookingsReportCsvBuilder.Build(report);

            // UTF-8 BOM så svensk Excel läser åäö korrekt
            var bytes = Encoding.UTF8.GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(csv))
                .ToArray();

            var fileName = $"bokningar_{report.From:yyyy-MM-dd}_{report.To:yyyy-MM-dd}.csv";
            return File(bytes, "text/csv; charset=utf-8", fileName);
        }

        [HttpPost]
        public async Task<ActionResult<BookingDTO>> CreateBooking([FromBody] CreateBookingDTO createDto)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            createDto.UserId = userId;
            var command = new CreateBookingCommand(createDto);
            var result = string.IsNullOrWhiteSpace(createDto.PaymentIntentId)
                ? await _mediator.SendAsync(command)
                : await _mediator.SendAsync(new ReconcilePaidBookingCommand(createDto.PaymentIntentId, userId));
            return HandleResult(result, booking => Ok(_mapper.ToBookingDto(booking)));
        }

        /// <summary>
        /// Slutför en bokning efter en genomförd onlinebetalning (redirect-retur, t.ex. Klarna).
        /// Bokningsuppgifterna hämtas serverside ur PaymentIntent-metadatan; idempotent.
        /// </summary>
        [HttpPost("from-payment")]
        public async Task<ActionResult<BookingDTO>> CreateFromPayment([FromBody] FinalizePaymentDTO body)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            // userId skickas med så avstämningen kan verifiera att betalningen tillhör anroparen.
            var result = await _mediator.SendAsync(new ReconcilePaidBookingCommand(body.PaymentIntentId, userId));
            return HandleResult(result, booking => Ok(_mapper.ToBookingDto(booking)));
        }

        [HttpGet("{id}")]
        public async Task<ActionResult<BookingDTO>> GetBookingById(Guid id)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var query = new GetBookingByIdQuery(id, userId, (User.IsInRole("Employee") || User.IsInRole("Admin")));
            var result = await _mediator.SendAsync(query);
            return HandleResult(result);
        }

        [HttpGet("me")]
        public async Task<ActionResult<List<BookingDTO>>> GetBookingsByUserId()
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var query = new GetBookingsByUserIdQuery(userId);
            var bookings = await _mediator.SendAsync(query);
            return Ok(bookings);
        }

        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateBooking(Guid id, [FromBody] UpdateBookingDTO updateDto)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var command = new UpdateBookingCommand(id, userId, (User.IsInRole("Employee") || User.IsInRole("Admin")), updateDto);
            var result = await _mediator.SendAsync(command);
            return HandleResult(result, booking => Ok(_mapper.ToBookingDto(booking)));
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> CancelBooking(Guid id)
        {
            if (!TryGetCurrentUserId(out var userId)) return Unauthorized();

            var command = new CancelBookingCommand(id, userId, (User.IsInRole("Employee") || User.IsInRole("Admin")));
            var result = await _mediator.SendAsync(command);
            return HandleResult(result);
        }

        /// <summary>Markera en passerad bokning som utebliven → drar no-show-avgift från sparat kort.</summary>
        [HttpPost("{id}/no-show")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<IActionResult> MarkNoShow(Guid id, CancellationToken ct)
        {
            var result = await _mediator.SendAsync(new MarkBookingNoShowCommand(id), ct);
            return HandleResult(result, () => Ok(new { message = "Bokningen har markerats som utebliven." }));
        }

        [HttpGet("availability")]
        [AllowAnonymous]
        public async Task<ActionResult<List<DateTime>>> GetAvailableTimeSlots(
            [FromQuery] Guid serviceId,
            [FromQuery] string employeeId,
            [FromQuery] DateTime date)
        {
            if (string.IsNullOrWhiteSpace(employeeId))
                return BadRequest("employeeId is required.");

            var query = new GetAvailableTimeSlotsQuery(serviceId, employeeId, date);
            var timeSlots = await _mediator.SendAsync(query);
            return Ok(timeSlots);
        }

        [HttpGet("user/{userId}")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<List<BookingDTO>>> GetBookingsByUserIdForEmployee(string userId)
        {
            var query = new GetBookingsByUserIdQuery(userId, requireManagementAccess: true);
            var bookings = await _mediator.SendAsync(query);
            return Ok(bookings);
        }

        [HttpGet]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<List<BookingDTO>>> GetAllBookings()
        {
            var query = new GetAllBookingsQuery();
            var bookings = await _mediator.SendAsync(query);
            return Ok(bookings);
        }

        [HttpGet("reception/day")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<List<BookingDTO>>> GetReceptionDay(
            [FromQuery] DateOnly date,
            CancellationToken cancellationToken)
        {
            var bookings = await _mediator.SendAsync(
                new GetReceptionDayQuery(date), cancellationToken);
            return Ok(bookings);
        }

        [HttpGet("reception/customers")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<List<ReceptionCustomerDTO>>> SearchReceptionCustomers(
            [FromQuery] string? query,
            CancellationToken cancellationToken)
        {
            var result = await _mediator.SendAsync(
                new SearchCustomerRecordsQuery(query ?? string.Empty),
                cancellationToken);
            return HandleResult(result);
        }

        [HttpPost("reception/customers")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<ReceptionCustomerDTO>> CreateReceptionCustomer(
            [FromBody] CreateReceptionCustomerDTO request,
            CancellationToken cancellationToken)
        {
            var result = await _mediator.SendAsync(
                new CreateCustomerRecordCommand(request),
                cancellationToken);
            return HandleResult(result);
        }

        [HttpPost("reception/bookings")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<BookingDTO>> CreateReceptionBooking(
            [FromBody] CreateReceptionBookingDTO request,
            CancellationToken cancellationToken)
        {
            if (!Enum.TryParse<Domain_Layer.Models.BookingSource>(
                    request.Source, ignoreCase: true, out var source))
            {
                return BadRequest("Unknown booking source.");
            }

            var result = await _mediator.SendAsync(new CreateReceptionBookingCommand(
                request.CustomerRecordId,
                request.ServiceId,
                request.EmployeeId,
                request.StartTime,
                source), cancellationToken);
            return HandleResult(result);
        }

        [HttpPut("{id}/workflow-status")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<BookingDTO>> SetReceptionWorkflowStatus(
            Guid id,
            [FromBody] SetReceptionWorkflowStatusRequest request,
            CancellationToken cancellationToken)
        {
            if (!Enum.TryParse<Domain_Layer.Models.BookingStatus>(
                    request.Status, ignoreCase: true, out var status))
            {
                return BadRequest("Unknown workflow status.");
            }

            var result = await _mediator.SendAsync(
                new SetReceptionWorkflowStatusCommand(id, status),
                cancellationToken);
            return HandleResult(result);
        }

        [HttpPut("{id}/employee")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<BookingDTO>> AssignEmployee(Guid id, [FromBody] AssignEmployeeRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.EmployeeId))
            {
                return BadRequest("EmployeeId is required.");
            }

            var command = new AssignEmployeeCommand
            {
                BookingId = id,
                EmployeeId = request.EmployeeId
            };

            var result = await _mediator.SendAsync(command);
            return HandleResult(result, onFailure: error => NotFound(error));
        }

        [HttpGet("assigned")]
        [Authorize(Roles = "Admin,Employee")]
        public async Task<ActionResult<List<BookingDTO>>> GetMyAssigned([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!TryGetCurrentUserId(out var employeeId)) return Unauthorized();

            var start = from ?? DateTime.UtcNow.Date;
            var end = to ?? start.AddDays(7);

            var query = new GetEmployeeBookingsQuery
            {
                EmployeeId = employeeId,
                From = start,
                To = end
            };
            var bookings = await _mediator.SendAsync(query);
            return Ok(bookings);
        }
    }

    public class AssignEmployeeRequest
    {
        public string EmployeeId { get; set; } = string.Empty;
    }

    public sealed record SetReceptionWorkflowStatusRequest(string Status);
}
