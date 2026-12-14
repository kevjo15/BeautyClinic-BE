using FluentValidation;

namespace Application_Layer.Commands.OrganizationAdministration.UpdateOrganizationProfile;

public sealed class UpdateOrganizationProfileCommandValidator
    : AbstractValidator<UpdateOrganizationProfileCommand>
{
    public UpdateOrganizationProfileCommandValidator()
    {
        RuleFor(command => command.Name).NotEmpty().MaximumLength(200);
        RuleFor(command => command.ContactEmail).EmailAddress().MaximumLength(254)
            .When(command => !string.IsNullOrWhiteSpace(command.ContactEmail));
        RuleFor(command => command.ContactPhone).MaximumLength(32);
    }
}
