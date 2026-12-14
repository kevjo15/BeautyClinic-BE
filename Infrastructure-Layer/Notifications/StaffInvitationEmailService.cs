using System.Net;
using Application_Layer.Interfaces;
using Microsoft.Extensions.Configuration;

namespace Infrastructure_Layer.Notifications;

public sealed class StaffInvitationEmailService : IStaffInvitationEmailService
{
    private readonly IEmailSender _emailSender;
    private readonly IConfiguration _configuration;

    public StaffInvitationEmailService(IEmailSender emailSender, IConfiguration configuration)
    {
        _emailSender = emailSender;
        _configuration = configuration;
    }

    public async Task SendInvitationAsync(
        string email,
        string? firstName,
        string userId,
        string token,
        string locationName,
        CancellationToken cancellationToken)
    {
        var appBaseUrl = (_configuration["Notifications:AppBaseUrl"] ?? "").TrimEnd('/');
        var brandName = _configuration["Notifications:BrandName"] ?? "ElsaBeauty";
        var supportEmail = _configuration["Notifications:SupportEmail"];
        var invitationLink =
            $"{appBaseUrl}/accept-staff-invitation" +
            $"?userId={Uri.EscapeDataString(userId)}" +
            $"&token={Uri.EscapeDataString(token)}";
        var greeting = string.IsNullOrWhiteSpace(firstName) ? "Hej!" : $"Hej {firstName}!";
        var message =
            $"{greeting}\n\nDu har bjudits in som medarbetare på {locationName}. " +
            "Öppna länken och välj ditt eget lösenord för att aktivera åtkomsten.";
        var (html, plainText) = EmailTemplateBuilder.BuildActionTemplate(
            "Aktivera ditt medarbetarkonto",
            message,
            "Aktivera konto",
            invitationLink,
            brandName,
            supportEmail,
            $"Du får detta mejl eftersom en administratör hos {WebUtility.HtmlEncode(brandName)} har bjudit in adressen.");
        await _emailSender.SendAsync(
            email,
            $"Du har bjudits in till {brandName}",
            plainText,
            html,
            cancellationToken);
    }

    public async Task SendAccessGrantedAsync(
        string email,
        string? firstName,
        string locationName,
        CancellationToken cancellationToken)
    {
        var appBaseUrl = (_configuration["Notifications:AppBaseUrl"] ?? "").TrimEnd('/');
        var brandName = _configuration["Notifications:BrandName"] ?? "ElsaBeauty";
        var supportEmail = _configuration["Notifications:SupportEmail"];
        var greeting = string.IsNullOrWhiteSpace(firstName) ? "Hej!" : $"Hej {firstName}!";
        var message = $"{greeting}\n\nDitt befintliga konto har fått medarbetaråtkomst till {locationName}.";
        var (html, plainText) = EmailTemplateBuilder.BuildActionTemplate(
            "Medarbetaråtkomst aktiverad",
            message,
            "Logga in",
            $"{appBaseUrl}/login",
            brandName,
            supportEmail,
            $"Åtkomsten tilldelades av en administratör hos {WebUtility.HtmlEncode(brandName)}.");
        await _emailSender.SendAsync(
            email,
            $"Medarbetaråtkomst hos {brandName}",
            plainText,
            html,
            cancellationToken);
    }
}
