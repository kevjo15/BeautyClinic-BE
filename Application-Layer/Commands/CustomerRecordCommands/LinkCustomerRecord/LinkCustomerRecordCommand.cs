using Application_Layer.DTOs;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.CustomerRecordCommands.LinkCustomerRecord;

/// <summary>
/// ADR 0022 steg 6. Kopplar det inloggade kontot till klinikens kundpost.
/// Anropet bär bara kontots ID — e-post, scope och matchning ägs av servern,
/// och kunden kan aldrig peka ut vilken post som ska kopplas.
/// </summary>
public sealed record LinkCustomerRecordCommand(string UserId)
    : IRequest<OperationResult<CustomerRecordLinkStatusDTO>>;
