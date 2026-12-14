using Application_Layer.Validators.ValidationExtensions;
using FluentValidation;

namespace Application_Layer.Commands.OrganizationAdministration.InviteStaff;

public sealed class InviteStaffCommandValidator : AbstractValidator<InviteStaffCommand>
{
    public InviteStaffCommandValidator()
    {
        RuleFor(command => command.LocationId).NotEmpty();
        RuleFor(command => command.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(command => command.LastName).NotEmpty().MaximumLength(100);
        RuleFor(command => command.Email).MustBeValidEmail().MaximumLength(254);
        // Ett okänt heltal i JSON blir annars ett giltigt enum-värde och skulle
        // tyst behandlas som Employee.
        RuleFor(command => command.Role).IsInEnum();
    }
}
