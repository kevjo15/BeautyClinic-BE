using System.Net;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using API_Layer.Hubs;
using Domain_Layer.Models;
using Infrastructure_Layer.Notifications;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace API_Layer.Notifications
{
    public class SignalRNotificationService : INotificationService
    {
        private readonly IHubContext<NotificationHub, INotificationClient> _hubContext;
        private readonly IUserRepository _userRepository;
        private readonly IEmailSender _emailSender;
        private readonly ISmsSender _smsSender;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SignalRNotificationService> _logger;

        public SignalRNotificationService(
            IHubContext<NotificationHub, INotificationClient> hubContext,
            IUserRepository userRepository,
            IEmailSender emailSender,
            ISmsSender smsSender,
            IConfiguration configuration,
            ILogger<SignalRNotificationService> logger)
        {
            _hubContext = hubContext;
            _userRepository = userRepository;
            _emailSender = emailSender;
            _smsSender = smsSender;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task SendBookingNotificationAsync(
            string userId,
            string title,
            string message,
            NotificationType type,
            Guid bookingId,
            NotificationDeliveryScope deliveryScope)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                _logger.LogWarning("Notification userId is empty.");
                return;
            }

            var notificationDto = new NotificationDTO
            {
                Id = Guid.NewGuid(),
                Title = title,
                Message = message,
                Type = type,
                CreatedAt = DateTimeOffset.UtcNow,
                IsRead = false,
                UserId = userId
            };

            try
            {
                var groupName = BusinessScopeSignalRGroupNames.User(deliveryScope, userId);
                await _hubContext.Clients.Group(groupName).ReceiveNotification(notificationDto);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SignalR notification failed for user {UserId}", userId);
            }

            var enableEmail = _configuration.GetValue<bool>("Notifications:EnableEmail");
            var enableSms = _configuration.GetValue<bool>("Notifications:EnableSms");

            if (!enableEmail && !enableSms)
            {
                return;
            }

            var failed = false;
            var attempted = false;
            UserModel? user = null;
            try
            {
                user = await _userRepository.FindByIdAsync(userId);
            }
            catch (Exception ex)
            {
                failed = true;
                _logger.LogWarning(ex, "Failed to load user for notifications {UserId}", userId);
            }

            if (user?.IsDeleted == true) return;

            if (enableEmail && !string.IsNullOrWhiteSpace(user?.Email))
            {
                attempted = true;
                var brandName = _configuration["Notifications:BrandName"];
                var logoUrl = _configuration["Notifications:BrandLogoUrl"];
                var supportEmail = _configuration["Notifications:SupportEmail"];
                var appBaseUrl = _configuration["Notifications:AppBaseUrl"];

                var template = EmailTemplateBuilder.BuildBookingTemplate(
                    title,
                    message,
                    brandName,
                    logoUrl,
                    supportEmail,
                    appBaseUrl);

                try
                {
                    await _emailSender.SendAsync(user.Email, title, template.PlainText, template.Html, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    failed = true;
                    _logger.LogWarning(ex, "Email notification failed for user {UserId}", userId);
                }
            }

            if (enableSms && !string.IsNullOrWhiteSpace(user?.PhoneNumber))
            {
                attempted = true;
                var smsMessage = $"{title}: {message}";
                try
                {
                    await _smsSender.SendAsync(user.PhoneNumber, smsMessage, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    failed = true;
                    _logger.LogWarning(ex, "SMS notification failed for user {UserId}", userId);
                }
            }
            if (failed || !attempted)
                throw new InvalidOperationException("Configured notification delivery did not complete.");
        }
    }
}
