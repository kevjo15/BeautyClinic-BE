using System.Net;
using System.Net.Http.Json;
using Application_Layer.DTOs;
using Application_Layer.Commands.BookingCommands.CancelBooking;
using Application_Layer.Commands.BookingCommands.SetReceptionWorkflowStatus;
using Application_Layer.Commands.BookingCommands.ReconcileNoShowFee;
using FakeItEasy;
using Test_Layer.TestDoubles;
using MediatR;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Owned_same_location_reschedule_and_cancel_persist_with_durable_cancellation()
    {
        var id = Guid.NewGuid();
        var start = SwedishTime.Now.AddDays(120).Date.AddHours(10);
        await EnsureElsaWorkDaysAsync(start);
        using (var setup = _factory!.Services.CreateScope())
        {
            var database = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            var duration = await database.Services.Where(item => item.Id == _serviceId).Select(item => item.Duration).SingleAsync();
            database.Bookings.Add(new BookingModel { Id = id, TenantId = _clinic.TenantId, OrganizationId = _clinic.OrganizationId,
                LocationId = _clinic.LocationId, UserId = _customerId.ToString(), ServiceId = _serviceId, EmployeeId = _employeeId,
                StartTime = start, EndTime = start.Add(duration), Status = BookingStatus.Active });
            await database.SaveChangesAsync();
        }
        using var move = AuthorizedRequest(HttpMethod.Put, $"/api/bookings/{id}", _customerToken);
        move.Content = JsonContent.Create(new UpdateBookingDTO { ServiceId = _serviceId, EmployeeId = _employeeId,
            StartTime = start.AddHours(2), EndTime = start.AddHours(2).AddMinutes(1) });
        using var moved = await _client!.SendAsync(move);
        Assert.That(moved.IsSuccessStatusCode, Is.True, await moved.Content.ReadAsStringAsync());
        var dto = await moved.Content.ReadFromJsonAsync<BookingDTO>();
        Assert.That(dto!.StartTime, Is.EqualTo(start.AddHours(2)));
        Assert.That(dto.EndTime, Is.GreaterThan(dto.StartTime.AddMinutes(1)), "Duration is server-owned.");
        using var cancel = AuthorizedRequest(HttpMethod.Delete, $"/api/bookings/{id}", _customerToken);
        using var cancelled = await _client.SendAsync(cancel);
        Assert.That(cancelled.IsSuccessStatusCode, Is.True, await cancelled.Content.ReadAsStringAsync());
        using var verify = _factory!.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        Assert.That((await db.Bookings.SingleAsync(item => item.Id == id)).Status, Is.EqualTo(BookingStatus.Cancelled));
        Assert.That(await db.NotificationOutbox.AnyAsync(item => item.BookingId == id && item.Kind == OutboxMessageKind.BookingCancellation), Is.True);
        Assert.That(await db.Notifications.AnyAsync(item => item.BookingId == id && item.Type == NotificationType.BookingCancellation), Is.True);
    }

    [Test]
    public async Task Concurrent_refresh_consumption_has_exactly_one_successor()
    {
        var user = _customerId.ToString();
        var hash = Guid.NewGuid().ToString("N");
        using (var setup = _factory!.Services.CreateScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            db.UserRefreshTokens.Add(NewRefresh(user, hash));
            await db.SaveChangesAsync();
        }
        using var first = _factory!.Services.CreateScope();
        using var second = _factory.Services.CreateScope();
        var successors = new[] { NewRefresh(user, Guid.NewGuid().ToString("N")), NewRefresh(user, Guid.NewGuid().ToString("N")) };
        var results = await Task.WhenAll(
            first.ServiceProvider.GetRequiredService<IRefreshTokenRepository>().TryRotateAsync(hash, successors[0], "127.0.0.1"),
            second.ServiceProvider.GetRequiredService<IRefreshTokenRepository>().TryRotateAsync(hash, successors[1], "127.0.0.1"));
        Assert.That(results.Count(item => item), Is.EqualTo(1));
        using var verify = _factory.Services.CreateScope();
        var database = verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var ids = successors.Select(item => item.Id).ToList();
        Assert.That(await database.UserRefreshTokens.CountAsync(item => ids.Contains(item.Id)), Is.EqualTo(1));
        Assert.That((await database.UserRefreshTokens.SingleAsync(item => item.TokenHash == hash)).RevokedAt, Is.Not.Null);
    }

    [Test]
    public async Task Password_reset_revokes_all_existing_refresh_sessions()
    {
        using var scope = _factory!.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var identity = new ApplicationUser { UserName = $"reset-{Guid.NewGuid():N}@elsabeauty.test", EmailConfirmed = true };
        identity.Email = identity.UserName;
        Assert.That((await users.CreateAsync(identity, "BeforeReset123!")).Succeeded, Is.True);
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        database.UserRefreshTokens.AddRange(NewRefresh(identity.Id, Guid.NewGuid().ToString("N")), NewRefresh(identity.Id, Guid.NewGuid().ToString("N")));
        await database.SaveChangesAsync();
        var resetToken = await users.GeneratePasswordResetTokenAsync(identity);
        var result = await scope.ServiceProvider.GetRequiredService<IUserRepository>().ResetPasswordWithTokenAsync(identity.Email!, resetToken, "AfterReset456!");
        Assert.That(result.Successful, Is.True, result.Error);
        Assert.That(await database.UserRefreshTokens.AsNoTracking().CountAsync(item => item.UserId == identity.Id && item.RevokedAt == null), Is.Zero);
        Assert.That(await users.CheckPasswordAsync(identity, "AfterReset456!"), Is.True);
    }

    [Test]
    public async Task Owned_and_guest_details_follow_verified_booking_location_without_a_client_header()
    {
        var guestEmail = await CreateGuestBookingForResendAsync();
        var token = _factory!.GuestEmails.LastManagementToken;
        var guestId = await FindGuestBookingIdAsync(guestEmail);
        var locationId = Guid.NewGuid(); var ownedId = Guid.NewGuid();
        var slug = $"review-{locationId:N}";
        using (var setup = _factory.Services.CreateScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            db.Locations.Add(new LocationModel { Id = locationId, TenantId = _clinic.TenantId, OrganizationId = _clinic.OrganizationId,
                Name = "Granskningsfilial", Slug = slug, IsActive = true, IsPublic = true, CreatedAt = DateTime.UtcNow });
            var guest = await db.Bookings.SingleAsync(item => item.Id == guestId);
            guest.LocationId = locationId;
            db.Bookings.Add(new BookingModel { Id = ownedId, TenantId = _clinic.TenantId, OrganizationId = _clinic.OrganizationId,
                LocationId = locationId, UserId = _customerId.ToString(), ServiceId = _serviceId,
                StartTime = SwedishTime.Now.AddDays(100), EndTime = SwedishTime.Now.AddDays(100).AddHours(1), Status = BookingStatus.Active });
            await db.SaveChangesAsync();
        }
        using var own = AuthorizedRequest(HttpMethod.Get, $"/api/bookings/{ownedId}", _customerToken);
        using var ownResponse = await _client!.SendAsync(own);
        Assert.That(ownResponse.IsSuccessStatusCode, Is.True, await ownResponse.Content.ReadAsStringAsync());
        var detail = await ownResponse.Content.ReadFromJsonAsync<BookingDTO>();
        Assert.That(detail!.LocationId, Is.EqualTo(locationId));
        Assert.That(detail.LocationSlug, Is.EqualTo(slug));
        using var outsider = AuthorizedRequest(HttpMethod.Get, $"/api/bookings/{ownedId}", _outsiderToken);
        using var outsiderResponse = await _client.SendAsync(outsider);
        Assert.That(outsiderResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        using var staff = AuthorizedRequest(HttpMethod.Get, $"/api/bookings/{ownedId}", _employeeToken);
        using var staffResponse = await _client.SendAsync(staff);
        Assert.That(staffResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "Ownership dispatch cannot transfer a staff membership.");
        using var guestRequest = new HttpRequestMessage(HttpMethod.Get, "/api/public/bookings/manage");
        guestRequest.Headers.TryAddWithoutValidation("Authorization", $"BookingToken {token}");
        using var guestResponse = await _client.SendAsync(guestRequest);
        Assert.That(guestResponse.IsSuccessStatusCode, Is.True, await guestResponse.Content.ReadAsStringAsync());
        using var cancel = AuthorizedRequest(HttpMethod.Delete, $"/api/bookings/{ownedId}", _customerToken);
        using var cancellation = await _client.SendAsync(cancel);
        Assert.That(cancellation.IsSuccessStatusCode, Is.True, await cancellation.Content.ReadAsStringAsync());
        using var verify = _factory.Services.CreateScope();
        Assert.That(await verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>().NotificationOutbox
            .AnyAsync(item => item.BookingId == ownedId && item.LocationId == locationId && item.Kind == OutboxMessageKind.BookingCancellation), Is.True);
    }

    [Test]
    public async Task Rolled_back_cancellation_keeps_booking_notification_and_outbox_together()
    {
        var id = Guid.NewGuid();
        using (var setup = _factory!.Services.CreateScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            db.Bookings.Add(new BookingModel { Id = id, TenantId = _clinic.TenantId, OrganizationId = _clinic.OrganizationId,
                LocationId = _clinic.LocationId, UserId = _customerId.ToString(), ServiceId = _serviceId,
                StartTime = SwedishTime.Now.AddDays(99), EndTime = SwedishTime.Now.AddDays(99).AddHours(1), Status = BookingStatus.Active });
            await db.SaveChangesAsync();
        }
        using (var execute = CreateScopedClinicScope())
        {
            var services = execute.ServiceProvider;
            await using var transaction = await services.GetRequiredService<IApplicationTransactionManager>()
                .BeginAsync(ApplicationTransactionIsolation.Serializable, CancellationToken.None);
            var bookings = services.GetRequiredService<IBookingRepository>();
            var booking = (await bookings.GetByIdAsync(id))!;
            booking.Status = BookingStatus.Cancelled;
            CriticalNotificationQueue.Stage(services.GetRequiredService<INotificationRepository>(),
                services.GetRequiredService<INotificationOutboxRepository>(), booking, "Avbokning", "Avbokad",
                NotificationType.BookingCancellation, DateTime.UtcNow);
            await bookings.UpdateAsync(booking);
            await transaction.RollbackAsync(CancellationToken.None);
        }
        using var verify = _factory!.Services.CreateScope();
        var database = verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        Assert.That((await database.Bookings.SingleAsync(item => item.Id == id)).Status, Is.EqualTo(BookingStatus.Active));
        Assert.That(await database.Notifications.AnyAsync(item => item.BookingId == id), Is.False);
        Assert.That(await database.NotificationOutbox.AnyAsync(item => item.BookingId == id), Is.False);
    }

    [Test]
    public async Task A_slow_old_reminder_acknowledges_only_its_own_generation()
    {
        var bookingId = Guid.NewGuid();
        var oldGeneration = DateTime.UtcNow.AddHours(-2);
        var nextGeneration = oldGeneration.AddMinutes(1);
        using (var execute = CreateScopedClinicScope())
        {
            var outbox = execute.ServiceProvider.GetRequiredService<INotificationOutboxRepository>();
            await outbox.EnqueueAsync(OutboxMessageKind.BookingReminder, bookingId, oldGeneration);
            await outbox.EnqueueAsync(OutboxMessageKind.BookingReminder, bookingId, nextGeneration);
            await outbox.MarkReminderGenerationSentAsync(bookingId, oldGeneration, DateTime.UtcNow, CancellationToken.None);
        }
        using var verify = _factory!.Services.CreateScope();
        var rows = await verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>().NotificationOutbox.AsNoTracking()
            .Where(row => row.BookingId == bookingId).OrderBy(row => row.CreatedAtUtc).ToListAsync();
        Assert.That(rows.Count, Is.EqualTo(2));
        Assert.That(rows[0].SentAtUtc, Is.Not.Null);
        Assert.That(rows[1].SentAtUtc, Is.Null, "The new time still requires durable delivery.");
    }

    [Test]
    public async Task Legacy_database_history_stops_automatic_squashed_baseline_migration()
    {
        using var scope = _factory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var legacyId = "20200101000000_ReviewLegacyBaseline";
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES ({legacyId}, {"8.0.0"})");
        try
        {
            Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseMigrationSafety.EnsureKnownHistoryAsync(db));
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM [__EFMigrationsHistory] WHERE [MigrationId] = {legacyId}");
        }
        await DatabaseMigrationSafety.EnsureKnownHistoryAsync(db);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Concurrent_chat_activity_cannot_restore_a_removed_employee(bool readReceipt)
    {
        var conversationId = Guid.NewGuid(); var messageId = Guid.NewGuid();
        using (var setup = CreateScopedClinicScope())
            await setup.ServiceProvider.GetRequiredService<IConversationRepository>().CreateAsync(new ConversationModel
            {
                Id = conversationId, CreatedAt = DateTime.UtcNow,
                ParticipantIds = [_customerId, Guid.Parse(_employeeId)],
                Messages = [new MessageModel { Id = messageId, ConversationId = conversationId,
                    SenderId = _customerId, Content = "Granskningsmeddelande", SentAt = DateTime.UtcNow }]
            });
        using var oldActivity = CreateScopedClinicScope();
        using var reassignment = CreateScopedClinicScope();
        var oldRepository = oldActivity.ServiceProvider.GetRequiredService<IConversationRepository>();
        var newRepository = reassignment.ServiceProvider.GetRequiredService<IConversationRepository>();
        var oldSnapshot = (await oldRepository.GetByIdAsync(conversationId))!;
        var reassigned = (await newRepository.GetByIdAsync(conversationId))!;
        reassigned.ParticipantIds = [_customerId, Guid.Parse(_outsiderId)];
        await newRepository.UpdateAsync(reassigned);
        if (readReceipt) oldSnapshot.Messages.Single().ReadAt = DateTime.UtcNow;
        else oldSnapshot.LastMessageAt = DateTime.UtcNow;
        await oldRepository.UpdateAsync(oldSnapshot);
        using var verify = CreateScopedClinicScope();
        var current = (await verify.ServiceProvider.GetRequiredService<IConversationRepository>().GetByIdAsync(conversationId))!;
        Assert.That(current.ParticipantIds, Does.Contain(Guid.Parse(_outsiderId)));
        Assert.That(current.ParticipantIds, Does.Not.Contain(Guid.Parse(_employeeId)));
        if (readReceipt) Assert.That(current.Messages.Single().ReadAt, Is.Not.Null);
        else Assert.That(current.LastMessageAt, Is.Not.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Booking_mutation_waits_for_reschedule_and_reads_its_committed_time(bool cancel)
    {
        var id = Guid.NewGuid(); var start = SwedishTime.Now.AddDays(130).Date.AddHours(10);
        using (var setup = _factory!.Services.CreateScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            db.Bookings.Add(new BookingModel { Id = id, TenantId = _clinic.TenantId, OrganizationId = _clinic.OrganizationId,
                LocationId = _clinic.LocationId, UserId = _customerId.ToString(), ServiceId = _serviceId, EmployeeId = _employeeId,
                StartTime = start, EndTime = start.AddHours(1), Status = BookingStatus.Active });
            await db.SaveChangesAsync();
        }
        using var reschedule = CreateScopedClinicScope();
        using var operation = _factory!.Services.CreateScope();
        operation.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>().Initialize(new ResolvedBusinessScope(
            _clinic.TenantId, _clinic.OrganizationId, _clinic.LocationId, _employeeId, null, null, LocationMembershipRole.Employee));
        var lease = await reschedule.ServiceProvider.GetRequiredService<IBookingMutationLock>().AcquireAsync(id, CancellationToken.None);
        var transaction = await reschedule.ServiceProvider.GetRequiredService<IApplicationTransactionManager>()
            .BeginAsync(ApplicationTransactionIsolation.Serializable, CancellationToken.None);
        var bookings = reschedule.ServiceProvider.GetRequiredService<IBookingRepository>();
        var booking = (await bookings.GetByIdAsync(id))!;
        var mediator = operation.ServiceProvider.GetRequiredService<IMediator>();
        async Task<bool> RunOtherMutation() => cancel
            ? (await mediator.Send(new CancelBookingCommand(id, _customerId.ToString(), false))).Successful
            : (await mediator.Send(new SetReceptionWorkflowStatusCommand(id, BookingStatus.Arrived))).Successful;
        var pending = RunOtherMutation();
        try
        {
            await Task.Delay(200);
            Assert.That(pending.IsCompleted, Is.False, "The competing decision must wait for the booking lease.");
            booking.StartTime = start.AddHours(2); booking.EndTime = start.AddHours(3);
            await bookings.UpdateAsync(booking);
            await transaction.CommitAsync(CancellationToken.None);
        }
        finally
        {
            await transaction.DisposeAsync(); await lease.DisposeAsync();
        }
        Assert.That(await pending, Is.True);
        using var verify = _factory.Services.CreateScope();
        var current = await verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>().Bookings.SingleAsync(item => item.Id == id);
        Assert.That(current.StartTime, Is.EqualTo(start.AddHours(2)));
        Assert.That(current.EndTime, Is.EqualTo(start.AddHours(3)));
        Assert.That(current.Status, Is.EqualTo(cancel ? BookingStatus.Cancelled : BookingStatus.Arrived));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task No_show_webhook_waits_for_sql_commit_and_refunds_only_an_unrecorded_charge(bool commit)
    {
        var id = Guid.NewGuid(); var start = SwedishTime.Now.AddDays(-2);
        using (var setup = _factory!.Services.CreateScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            db.Bookings.Add(new BookingModel { Id = id, TenantId = _clinic.TenantId, OrganizationId = _clinic.OrganizationId,
                LocationId = _clinic.LocationId, UserId = _customerId.ToString(), ServiceId = _serviceId, EmployeeId = _employeeId,
                StartTime = start, EndTime = start.AddHours(1), Status = BookingStatus.Active });
            await db.SaveChangesAsync();
        }
        using var command = CreateScopedClinicScope();
        using var webhook = CreateScopedClinicScope();
        var stripe = A.Fake<IStripePaymentService>();
        var metadata = new Dictionary<string, string> { ["purpose"] = NoShowFeePayment.Purpose,
            ["bookingId"] = id.ToString(), ["tenantId"] = _clinic.TenantId.ToString(),
            ["organizationId"] = _clinic.OrganizationId.ToString(), ["locationId"] = _clinic.LocationId.ToString() };
        A.CallTo(() => stripe.GetPaymentIntentAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_sql_fee", A<CancellationToken>._))
            .Returns(new PaymentIntentInfo("succeeded", 20000, false, metadata));
        A.CallTo(() => stripe.RefundAsync(A<string>._, A<string>._, A<long?>._, A<string>._, A<CancellationToken>._))
            .Returns(new StripeRefundResult(true, null));
        var services = webhook.ServiceProvider;
        services.GetRequiredService<IAuditActorContext>().UseIntegrationActor(AuditIntegrations.StripeWebhook);
        var handler = new ReconcileNoShowFeeCommandHandler(stripe, MerchantPaymentFakes.Connected(),
            services.GetRequiredService<IBookingRepository>(), services.GetRequiredService<IBookingMutationLock>(),
            services.GetRequiredService<IBusinessScopeAccessor>(), services.GetRequiredService<IBusinessScopeDispatcher>(),
            services.GetRequiredService<IAuditActorContext>(), services.GetRequiredService<IAuditEventWriter>());
        var lease = await command.ServiceProvider.GetRequiredService<IBookingMutationLock>().AcquireAsync(id, CancellationToken.None);
        var transaction = await command.ServiceProvider.GetRequiredService<IApplicationTransactionManager>()
            .BeginAsync(ApplicationTransactionIsolation.Serializable, CancellationToken.None);
        var pending = handler.Handle(new("pi_sql_fee"), CancellationToken.None);
        try
        {
            await Task.Delay(200);
            Assert.That(pending.IsCompleted, Is.False);
            var repository = command.ServiceProvider.GetRequiredService<IBookingRepository>();
            var booking = (await repository.GetByIdAsync(id))!;
            booking.NoShowFeeChargedAt = SwedishTime.Now; booking.Status = BookingStatus.NoShow;
            await repository.UpdateAsync(booking);
            if (commit) await transaction.CommitAsync(CancellationToken.None);
        }
        finally { await transaction.DisposeAsync(); await lease.DisposeAsync(); }
        var result = await pending;
        Assert.That(result.Successful, Is.EqualTo(commit));
        using var verify = _factory!.Services.CreateScope();
        var current = await verify.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>().Bookings.SingleAsync(item => item.Id == id);
        Assert.That(current.Status, Is.EqualTo(commit ? BookingStatus.NoShow : BookingStatus.Active));
        Assert.That(current.NoShowFeeChargedAt.HasValue, Is.EqualTo(commit));
        var refund = A.CallTo(() => stripe.RefundAsync(MerchantPaymentFakes.ConnectedAccountId, "pi_sql_fee", null,
            MerchantPaymentFakes.ConnectedAccountId + ":noshow-unrecorded-pi_sql_fee", A<CancellationToken>._));
        if (commit) refund.MustNotHaveHappened(); else refund.MustHaveHappenedOnceExactly();
    }

    private static UserRefreshToken NewRefresh(string userId, string hash) => new()
    { Id = Guid.NewGuid(), UserId = userId, TokenHash = hash, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(1) };
}
