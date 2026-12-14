using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.ReceptionCommands.CreateCustomerRecord;

public sealed class CreateCustomerRecordCommandHandler
    : IRequestHandler<CreateCustomerRecordCommand, OperationResult<ReceptionCustomerDTO>>
{
    private readonly IBookingAuthorizationService _authorization;
    private readonly ICustomerRecordRepository _customers;
    private readonly IAuditEventWriter _audit;

    public CreateCustomerRecordCommandHandler(
        IBookingAuthorizationService authorization,
        ICustomerRecordRepository customers,
        IAuditEventWriter audit)
    {
        _authorization = authorization;
        _customers = customers;
        _audit = audit;
    }

    public async Task<OperationResult<ReceptionCustomerDTO>> Handle(
        CreateCustomerRecordCommand request,
        CancellationToken cancellationToken)
    {
        _authorization.EnsureCanOperateReception();

        var firstName = request.Customer.FirstName.Trim();
        var lastName = request.Customer.LastName.Trim();
        var email = CustomerContact.NullIfBlank(request.Customer.Email);
        var phone = CustomerContact.NullIfBlank(request.Customer.PhoneNumber);

        if (!CustomerContact.IsValidName(firstName) || !CustomerContact.IsValidName(lastName))
        {
            return OperationResult<ReceptionCustomerDTO>.Failure(
                "Förnamn och efternamn krävs och får vara högst 100 tecken.",
                OperationFailureType.Validation);
        }
        if (email is null && phone is null)
        {
            return OperationResult<ReceptionCustomerDTO>.Failure(
                "Ange e-post eller telefonnummer.",
                OperationFailureType.Validation);
        }
        if (email is not null && !CustomerContact.IsValidEmail(email))
        {
            return OperationResult<ReceptionCustomerDTO>.Failure(
                "Ange en giltig e-postadress.",
                OperationFailureType.Validation);
        }

        var normalizedPhone = CustomerContact.NormalizePhone(phone);
        if (phone is not null && (phone.Length > CustomerContact.MaxPhoneLength || normalizedPhone is null))
        {
            return OperationResult<ReceptionCustomerDTO>.Failure(
                "Ange ett giltigt telefonnummer.",
                OperationFailureType.Validation);
        }

        var now = DateTime.UtcNow;
        var customer = new CustomerRecordModel
        {
            Id = Guid.NewGuid(),
            FirstName = firstName,
            LastName = lastName,
            Email = email,
            PhoneNumber = phone,
            NormalizedEmail = email is null ? null : CustomerContact.NormalizeEmail(email),
            NormalizedPhoneNumber = normalizedPhone,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.CustomerRecordCreated,
            AuditTargetTypes.CustomerRecord,
            customer.Id.ToString(),
            AuditOutcome.Success,
            IncludeLocation: true));
        await _customers.AddAsync(customer);

        return OperationResult<ReceptionCustomerDTO>.Success(new ReceptionCustomerDTO
        {
            Id = customer.Id,
            FirstName = customer.FirstName,
            LastName = customer.LastName,
            Email = customer.Email,
            PhoneNumber = customer.PhoneNumber,
            HasLinkedAccount = false
        });
    }
}
