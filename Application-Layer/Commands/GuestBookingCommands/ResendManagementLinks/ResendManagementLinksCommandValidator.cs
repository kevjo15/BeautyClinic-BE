using FluentValidation;

namespace Application_Layer.Commands.GuestBookingCommands.ResendManagementLinks;

public sealed class ResendManagementLinksCommandValidator
    : AbstractValidator<ResendManagementLinksCommand>
{
    public ResendManagementLinksCommandValidator()
    {
        // Formatet får avvisas: det avslöjar ingenting om vem som är kund, bara
        // att texten inte är en e-postadress.
        RuleFor(command => command.Email)
            .NotEmpty().WithMessage("Ange din e-postadress.")
            .EmailAddress().WithMessage("Ange en giltig e-postadress.")
            .MaximumLength(254);
    }
}
