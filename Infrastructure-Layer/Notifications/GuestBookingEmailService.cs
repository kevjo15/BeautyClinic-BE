using System.Globalization;
using System.Net;
using Application_Layer.Interfaces;
using Microsoft.Extensions.Configuration;

namespace Infrastructure_Layer.Notifications;

/// <summary>
/// ADR 0022. Koden och hanteringstoken finns bara här och i mottagarens
/// inkorg — de får aldrig loggas, auditeras eller returneras i ett API-svar.
/// </summary>
public sealed class GuestBookingEmailService : IGuestBookingEmailService
{
    private static readonly CultureInfo Swedish = CultureInfo.GetCultureInfo("sv-SE");

    private readonly IEmailSender _emailSender;
    private readonly IConfiguration _configuration;

    public GuestBookingEmailService(IEmailSender emailSender, IConfiguration configuration)
    {
        _emailSender = emailSender;
        _configuration = configuration;
    }

    public async Task SendVerificationCodeAsync(
        string email,
        string firstName,
        string code,
        TimeSpan validFor,
        CancellationToken cancellationToken)
    {
        var brandName = BrandName;
        var minutes = (int)Math.Round(validFor.TotalMinutes);
        var subject = $"Din kod till {brandName}";
        var message =
            $"Hej {firstName}!\n\n" +
            $"Din kod är {code}\n\n" +
            $"Ange koden för att bekräfta din e-postadress och slutföra bokningen. " +
            $"Koden gäller i {minutes} minuter.\n\n" +
            "Tiden är inte bokad förrän du har slutfört bokningen. " +
            "Om du inte har försökt boka hos oss kan du bortse från det här mejlet.";

        var (html, plainText) = EmailTemplateBuilder.BuildBookingTemplate(
            title: "Bekräfta din e-postadress",
            message: message,
            brandName: brandName,
            logoUrl: _configuration["Notifications:BrandLogoUrl"],
            supportEmail: SupportEmail,
            appBaseUrl: null);

        await _emailSender.SendAsync(email, subject, plainText, html, cancellationToken);
    }

    public async Task SendBookingConfirmationAsync(
        GuestBookingConfirmationEmail confirmation,
        CancellationToken cancellationToken)
    {
        var brandName = BrandName;
        var manageLink = $"{AppBaseUrl}/boka/hantera?t={Uri.EscapeDataString(confirmation.ManagementToken)}";
        var employeeLine = string.IsNullOrWhiteSpace(confirmation.EmployeeName)
            ? ""
            : $"Hos: {confirmation.EmployeeName}\n";

        var subject = $"Din bokning hos {brandName}";
        var message =
            $"Hej {confirmation.FirstName}!\n\n" +
            "Din tid är bokad.\n\n" +
            $"Behandling: {confirmation.ServiceName}\n" +
            employeeLine +
            $"Tid: {confirmation.StartTime.ToString("dddd d MMMM yyyy 'kl.' HH:mm", Swedish)}\n" +
            $"Pris: {confirmation.Price.ToString("0.##", Swedish)} kr\n\n" +
            "Med knappen nedan kan du se och avboka just den här tiden. " +
            "Spara mejlet — länken är personlig och gäller bara den här bokningen.";

        var (html, plainText) = EmailTemplateBuilder.BuildActionTemplate(
            title: "Din bokning är bekräftad",
            message: message,
            actionText: "Visa min bokning",
            actionUrl: manageLink,
            brandName: brandName,
            supportEmail: SupportEmail,
            footerNote: $"Du får detta mejl eftersom en tid bokades hos {WebUtility.HtmlEncode(brandName)} med din e-postadress.");

        await _emailSender.SendAsync(confirmation.Email, subject, plainText, html, cancellationToken);
    }

    public async Task SendManagementLinksAsync(
        GuestManagementLinksEmail links,
        CancellationToken cancellationToken)
    {
        var brandName = BrandName;
        var greeting = string.IsNullOrWhiteSpace(links.FirstName)
            ? "Hej!"
            : $"Hej {links.FirstName}!";

        // Flera tider samlas i ett mejl, men bara den första får en knapp — en
        // knapp per bokning skulle se ut som flera olika ärenden.
        var first = links.Links[0];
        var others = links.Links.Skip(1).ToList();

        var lines = string.Join("\n", links.Links.Select(link =>
            $"• {link.ServiceName}, " +
            link.StartTime.ToString("dddd d MMMM yyyy 'kl.' HH:mm", Swedish)));

        var message =
            $"{greeting}\n\n" +
            (links.Links.Count == 1
                ? "Här är länken till din bokning igen.\n\n"
                : "Här är länkarna till dina kommande bokningar igen.\n\n") +
            lines +
            "\n\nLänken är personlig och gäller bara din egen bokning.";

        var extraLinks = others.Count == 0
            ? string.Empty
            : "\n\nÖvriga tider:\n" + string.Join("\n", others.Select(link =>
                $"{link.ServiceName}: {ManageLink(link.ManagementToken)}"));

        var (html, plainText) = EmailTemplateBuilder.BuildActionTemplate(
            title: links.Links.Count == 1 ? "Din bokning" : "Dina bokningar",
            message: message + extraLinks,
            actionText: "Visa min bokning",
            actionUrl: ManageLink(first.ManagementToken),
            brandName: brandName,
            supportEmail: SupportEmail,
            footerNote: $"Du får detta mejl eftersom någon bad om länken till en bokning hos {WebUtility.HtmlEncode(brandName)} med din e-postadress.");

        await _emailSender.SendAsync(links.Email, $"Din bokning hos {brandName}", plainText, html, cancellationToken);
    }

    private string ManageLink(string managementToken) =>
        $"{AppBaseUrl}/boka/hantera?t={Uri.EscapeDataString(managementToken)}";

    private string BrandName => _configuration["Notifications:BrandName"] ?? "ElsaBeauty";

    private string? SupportEmail => _configuration["Notifications:SupportEmail"];

    private string AppBaseUrl => (_configuration["Notifications:AppBaseUrl"] ?? "").TrimEnd('/');
}
