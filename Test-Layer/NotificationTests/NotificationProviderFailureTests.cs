using API_Layer.Hubs;
using API_Layer.Notifications;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using FakeItEasy;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.NotificationTests;

[TestFixture]
public sealed class NotificationProviderFailureTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Failed_enabled_email_is_reported_and_disabled_email_is_never_called(bool enabled)
    {
        var users = A.Fake<IUserRepository>();
        var email = A.Fake<IEmailSender>();
        A.CallTo(() => users.FindByIdAsync("customer")).Returns(new UserModel { Id = "customer", Email = "customer@example.test" });
        A.CallTo(() => email.SendAsync(A<string>._, A<string>._, A<string>._, A<string?>._, A<CancellationToken>._))
            .ThrowsAsync(new InvalidOperationException("provider unavailable"));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        { ["Notifications:EnableEmail"] = enabled.ToString(), ["Notifications:EnableSms"] = "false" }).Build();
        var service = new SignalRNotificationService(A.Fake<IHubContext<NotificationHub, INotificationClient>>(), users,
            email, A.Fake<ISmsSender>(), config, NullLogger<SignalRNotificationService>.Instance);
        var scope = new NotificationDeliveryScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Task Send() => service.SendBookingNotificationAsync("customer", "Avbokning", "Din tid är avbokad", NotificationType.BookingCancellation, Guid.NewGuid(), scope);
        if (enabled) Assert.ThrowsAsync<InvalidOperationException>(async () => await Send());
        else await Send();
        A.CallTo(() => email.SendAsync(A<string>._, A<string>._, A<string>._, A<string?>._, A<CancellationToken>._))
            .MustHaveHappened(enabled ? 1 : 0, Times.Exactly);
    }
}
