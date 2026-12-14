using Application_Layer.Validators.ValidationExtensions;
using FluentValidation;

namespace Application_Layer.Commands.OrganizationAdministration.UploadOrganizationLogo;

public sealed class UploadOrganizationLogoCommandValidator
    : AbstractValidator<UploadOrganizationLogoCommand>
{
    public UploadOrganizationLogoCommandValidator()
    {
        RuleFor(command => command.File).NotNull();
        RuleFor(command => command.File.Content).NotNull();
        RuleFor(command => command.File.Content.Length).GreaterThan(0);
        RuleFor(command => command.File.Content).MustBeValidImageSize();
        RuleFor(command => command.File.FileName).MustBeValidImageFileName();
        RuleFor(command => command.File.ContentType).MustBeValidImageContentType();
        RuleFor(command => command.File).MustHaveValidImageSignature()
            .When(command => command.File is { Content.Length: > 0 });
    }
}
