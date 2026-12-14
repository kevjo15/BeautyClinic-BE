using FluentValidation;

namespace Application_Layer.Commands.OrganizationAdministration.SetEmployeeLocationMembership;

public sealed class SetEmployeeLocationMembershipCommandValidator
    : AbstractValidator<SetEmployeeLocationMembershipCommand>
{
    public SetEmployeeLocationMembershipCommandValidator()
    {
        RuleFor(command => command.LocationId).NotEmpty();
        RuleFor(command => command.UserId).NotEmpty().MaximumLength(450);
    }
}
