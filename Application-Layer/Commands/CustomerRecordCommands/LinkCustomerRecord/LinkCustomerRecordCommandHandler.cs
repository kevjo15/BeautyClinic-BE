using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.CustomerRecordCommands.LinkCustomerRecord;

/// <summary>
/// ADR 0022. Kopplingen kräver att kontots e-post är bekräftad och att exakt en
/// aktiv, okopplad kundpost i organisationen har samma normaliserade adress.
/// Flera träffar slås aldrig ihop — de lämnas till kliniken.
/// </summary>
public sealed class LinkCustomerRecordCommandHandler
    : IRequestHandler<LinkCustomerRecordCommand, OperationResult<CustomerRecordLinkStatusDTO>>
{
    private readonly ICustomerRecordRepository _customers;
    private readonly IUserRepository _users;
    private readonly IAuditEventWriter _audit;

    public LinkCustomerRecordCommandHandler(
        ICustomerRecordRepository customers,
        IUserRepository users,
        IAuditEventWriter audit)
    {
        _customers = customers;
        _users = users;
        _audit = audit;
    }

    public async Task<OperationResult<CustomerRecordLinkStatusDTO>> Handle(
        LinkCustomerRecordCommand request,
        CancellationToken cancellationToken)
    {
        var status = await CustomerRecordLinking.ResolveStatusAsync(
            request.UserId, _customers, _users);
        if (status is null)
        {
            return OperationResult<CustomerRecordLinkStatusDTO>.Failure(
                "Kontot kunde inte hittas.", OperationFailureType.NotFound);
        }

        if (status.Value.Status.IsLinked)
        {
            // Redan kopplat: svara som lyckat i stället för att göra ett ofarligt
            // omförsök till ett fel för kunden.
            return OperationResult<CustomerRecordLinkStatusDTO>.Success(status.Value.Status);
        }

        if (status.Value.Status.RequiresConfirmedEmail)
        {
            return OperationResult<CustomerRecordLinkStatusDTO>.Failure(
                "Bekräfta din e-postadress först, så kan vi hämta dina tidigare bokningar.",
                OperationFailureType.Validation);
        }

        if (status.Value.Status.RequiresClinicAssistance)
        {
            return OperationResult<CustomerRecordLinkStatusDTO>.Failure(
                "Vi hittade flera uppgifter med din e-postadress. Kontakta oss så hjälper vi dig.",
                OperationFailureType.Conflict);
        }

        if (status.Value.Candidate is null)
        {
            return OperationResult<CustomerRecordLinkStatusDTO>.Failure(
                "Vi hittade inga tidigare bokningar att koppla till ditt konto.",
                OperationFailureType.NotFound);
        }

        var candidate = status.Value.Candidate;
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.CustomerRecordLinked,
            AuditTargetTypes.CustomerRecord,
            candidate.Id.ToString(),
            AuditOutcome.Success,
            IncludeLocation: true));

        if (!await _customers.TryLinkToUserAsync(candidate.Id, request.UserId))
        {
            _audit.DiscardStaged();
            return OperationResult<CustomerRecordLinkStatusDTO>.Failure(
                "Vi kunde inte koppla uppgifterna just nu. Kontakta oss så hjälper vi dig.",
                OperationFailureType.Conflict);
        }

        return OperationResult<CustomerRecordLinkStatusDTO>.Success(new CustomerRecordLinkStatusDTO
        {
            IsLinked = true
        });
    }
}

/// <summary>
/// Delad statusbedömning för läsning och koppling, så knappen kunden ser och
/// åtgärden servern utför bygger på exakt samma regel.
/// </summary>
public static class CustomerRecordLinking
{
    /// <summary>Fler än en träff räcker för att avgöra tvetydighet.</summary>
    private const int CandidateProbeLimit = 2;

    public static async Task<(CustomerRecordLinkStatusDTO Status, CustomerRecordModel? Candidate)?>
        ResolveStatusAsync(
            string userId,
            ICustomerRecordRepository customers,
            IUserRepository users)
    {
        var user = await users.FindByIdAsync(userId);
        if (user is null || user.IsDeleted)
        {
            return null;
        }

        if (await customers.GetLinkedRecordAsync(userId) is not null)
        {
            return (new CustomerRecordLinkStatusDTO { IsLinked = true }, null);
        }

        // En obekräftad adress bevisar ingenting: utan detta krav skulle den som
        // registrerar sig med någon annans adress kunna ta över deras historik.
        if (!user.EmailConfirmed || string.IsNullOrWhiteSpace(user.Email))
        {
            return (new CustomerRecordLinkStatusDTO { RequiresConfirmedEmail = true }, null);
        }

        var candidates = await customers.FindLinkableByNormalizedEmailAsync(
            CustomerContact.NormalizeEmail(user.Email), CandidateProbeLimit);

        return candidates.Count switch
        {
            1 => (new CustomerRecordLinkStatusDTO { CanLink = true }, candidates[0]),
            > 1 => (new CustomerRecordLinkStatusDTO { RequiresClinicAssistance = true }, null),
            _ => (new CustomerRecordLinkStatusDTO(), null)
        };
    }
}
