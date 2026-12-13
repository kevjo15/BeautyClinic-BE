using Application_Layer.DTOs;
using Domain_Layer.Common;
using Domain_Layer.Models;
using MediatR;

namespace Application_Layer.Commands.BookingCommands.SetReceptionWorkflowStatus;

public sealed record SetReceptionWorkflowStatusCommand(
    Guid BookingId,
    BookingStatus Status) : IRequest<OperationResult<BookingDTO>>;
