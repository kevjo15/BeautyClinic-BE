using Domain_Layer.Common;
using Domain_Layer.Models;
using MediatR;

namespace Application_Layer.Commands.BookingCommands.ReconcileNoShowFee;

public sealed record ReconcileNoShowFeeCommand(string PaymentIntentId)
    : IRequest<OperationResult<BookingModel>>;
