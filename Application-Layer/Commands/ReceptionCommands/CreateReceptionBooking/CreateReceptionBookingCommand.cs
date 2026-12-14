using Application_Layer.DTOs;
using Domain_Layer.Common;
using Domain_Layer.Models;
using MediatR;

namespace Application_Layer.Commands.ReceptionCommands.CreateReceptionBooking;

public sealed record CreateReceptionBookingCommand(
    Guid CustomerRecordId,
    Guid ServiceId,
    string EmployeeId,
    DateTime StartTime,
    BookingSource Source) : IRequest<OperationResult<BookingDTO>>;
