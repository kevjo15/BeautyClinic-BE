using Application_Layer.Commands.BookingCommands.UpdateBooking;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Test_Layer.TestDoubles;

namespace Test_Layer.BookingTests;

[TestFixture]
public sealed class UpdateBookingSafetyTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task A_prepaid_booking_cannot_change_to_another_treatment_even_for_staff(bool staff)
    {
        var repository = A.Fake<IBookingRepository>();
        var booking = new BookingModel { Id = Guid.NewGuid(), UserId = "owner", ServiceId = Guid.NewGuid(),
            StartTime = SwedishTime.Now.AddDays(10), EndTime = SwedishTime.Now.AddDays(10).AddHours(1),
            Status = BookingStatus.Active, PaymentStatus = PaymentStatus.PaidInFull, AmountPaid = 100 };
        A.CallTo(() => repository.GetByIdAsync(booking.Id)).Returns(booking);
        var services = A.Fake<IServiceRepository>();
        var handler = new UpdateBookingCommandHandler(repository, A.Fake<IApplicationMapper>(), services,
            A.Fake<IMediator>(), A.Fake<INotificationService>(), A.Fake<IBookingAuthorizationService>(),
            A.Fake<ILocationStaffRepository>(), A.Fake<IEmployeeServiceEligibilityRepository>(), A.Fake<Application_Layer.Common.IWorkingTimeService>(),
            A.Fake<IAuditEventWriter>(), A.Fake<ICustomerRecordRepository>(), ApplicationTransactionFakes.Create(),
            A.Fake<IConversationRepository>(), NullLogger<UpdateBookingCommandHandler>.Instance, Test_Layer.TestDoubles.BookingReviewFakes.MutationLock());
        var result = await handler.Handle(new UpdateBookingCommand(booking.Id, "owner", staff,
            new UpdateBookingDTO { ServiceId = Guid.NewGuid(), StartTime = booking.StartTime, EndTime = booking.EndTime }), CancellationToken.None);
        Assert.That(result.Successful, Is.False);
        Assert.That(booking.PaymentStatus, Is.EqualTo(PaymentStatus.PaidInFull));
        Assert.That(booking.AmountPaid, Is.EqualTo(100));
        A.CallTo(() => repository.UpdateAsync(A<BookingModel>._)).MustNotHaveHappened();
        A.CallTo(() => services.GetServiceByIdAsync(A<Guid>._)).MustNotHaveHappened();
    }
}
