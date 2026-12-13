using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.ReceptionCommands.CreateCustomerRecord;

public sealed record CreateCustomerRecordCommand(CreateReceptionCustomerDTO Customer)
    : IRequest<OperationResult<ReceptionCustomerDTO>>;
