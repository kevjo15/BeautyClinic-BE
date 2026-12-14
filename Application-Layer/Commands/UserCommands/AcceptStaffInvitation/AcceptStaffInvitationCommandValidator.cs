using Application_Layer.Validators.ValidationExtensions;
using FluentValidation;

namespace Application_Layer.Commands.UserCommands.AcceptStaffInvitation;

public sealed class AcceptStaffInvitationCommandValidator
    : AbstractValidator<AcceptStaffInvitationCommand>
{
    public AcceptStaffInvitationCommandValidator()
    {
        RuleFor(command => command.UserId).NotEmpty();
        RuleFor(command => command.Token).NotEmpty();
        RuleFor(command => command.Password).MustBeValidPassword();
        RuleFor(command => command.ConfirmPassword)
            .Equal(command => command.Password)
            .WithMessage("Passwords do not match.");
    }
}
