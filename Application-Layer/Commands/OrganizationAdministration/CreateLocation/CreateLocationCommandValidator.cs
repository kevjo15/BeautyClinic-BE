using Application_Layer.Common;
using FluentValidation;

namespace Application_Layer.Commands.OrganizationAdministration.CreateLocation;

public sealed class CreateLocationCommandValidator : AbstractValidator<CreateLocationCommand>
{
    public CreateLocationCommandValidator()
    {
        RuleFor(command => command.Name)
            .NotEmpty()
            .MaximumLength(200);

        // Adressen får bara skrivas med gemener, siffror och bindestreck. Allt
        // annat kodas om av webbläsaren och blir omöjligt att säga i telefon.
        RuleFor(command => command.Slug)
            .Must(LocationSlug.IsWellFormed)
            .WithMessage(
                "Adressen får bara innehålla små bokstäver, siffror och bindestreck.")
            .When(command => !string.IsNullOrWhiteSpace(command.Slug));

        RuleFor(command => command.TimeZoneId)
            .NotEmpty()
            .MaximumLength(100)
            .Must(BeKnownTimeZone)
            .WithMessage("TimeZoneId must identify an installed IANA time zone.");

        RuleFor(command => command.AddressLine1).NotEmpty().MaximumLength(200);
        RuleFor(command => command.AddressLine2).MaximumLength(200);
        RuleFor(command => command.PostalCode).NotEmpty().MaximumLength(20);
        RuleFor(command => command.City).NotEmpty().MaximumLength(100);
        RuleFor(command => command.CountryCode)
            .NotEmpty()
            .Length(2)
            .Matches("^[A-Za-z]{2}$");
        RuleFor(command => command.ContactEmail).EmailAddress().MaximumLength(254)
            .When(command => !string.IsNullOrWhiteSpace(command.ContactEmail));
        RuleFor(command => command.ContactPhone).MaximumLength(32);
        RuleFor(command => command.VisitInstructions).MaximumLength(1000);
    }

    private static bool BeKnownTimeZone(string? timeZoneId)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId!);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }
}
