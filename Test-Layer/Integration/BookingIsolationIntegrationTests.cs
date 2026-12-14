using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application_Layer.Commands.BookingCommands.CancelBooking;
using Application_Layer.Commands.BookingCommands.CreateBooking;
using Application_Layer.Commands.ScheduleCommands.SetEmployeeSchedule;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Queries.BookingQueries.GetAllBookings;
using Application_Layer.Queries.UserQueries.GetEmployees;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using Domain_Layer.Common;
using Infrastructure_Layer.Database;
using Infrastructure_Layer.Identity;
using Infrastructure_Layer.Tenancy;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [Test]
    public async Task Elsa_http_booking_and_availability_paths_cannot_observe_or_mutate_second_tenant_data()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();

        using var byIdRequest = AuthorizedRequest(
            HttpMethod.Get,
            $"/api/bookings/{secondary.BookingId}",
            _customerToken);
        using var byIdResponse = await _client!.SendAsync(byIdRequest);

        using var listRequest = AuthorizedRequest(HttpMethod.Get, "/api/bookings", _employeeToken);
        using var listResponse = await _client.SendAsync(listRequest);
        var visibleBookings = await listResponse.Content.ReadFromJsonAsync<List<BookingDTO>>() ?? [];

        using var updateRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/bookings/{secondary.BookingId}",
            _employeeToken);
        updateRequest.Content = JsonContent.Create(new UpdateBookingDTO
        {
            ServiceId = _serviceId,
            EmployeeId = _employeeId,
            StartTime = secondary.StartTime.AddDays(1),
            EndTime = secondary.StartTime.AddDays(1).AddMinutes(30)
        });
        using var updateResponse = await _client.SendAsync(updateRequest);

        using var cancelRequest = AuthorizedRequest(
            HttpMethod.Delete,
            $"/api/bookings/{secondary.BookingId}",
            _employeeToken);
        using var cancelResponse = await _client.SendAsync(cancelRequest);

        using var scheduleResponse = await _client.GetAsync(
            $"/api/schedules/{secondary.EmployeeId}");

        var from = secondary.WorkDay.ToString("yyyy-MM-dd");
        using var workDaysResponse = await _client.GetAsync(
            $"/api/workdays/{secondary.EmployeeId}?from={from}&to={from}");

        using var availabilityResponse = await _client.GetAsync(
            $"/api/bookings/availability?serviceId={_serviceId}&employeeId={secondary.EmployeeId}&date={from}");
        var availability = await availabilityResponse.Content
            .ReadFromJsonAsync<List<AvailableTimeSlotDTO>>() ?? [];

        using var employeesRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/users/employees",
            _customerToken);
        using var employeesResponse = await _client.SendAsync(employeesRequest);
        var employees = await employeesResponse.Content.ReadFromJsonAsync<List<EmployeeDTO>>() ?? [];

        using var notificationsRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/notifications?limit=50",
            _customerToken);
        using var notificationsResponse = await _client.SendAsync(notificationsRequest);
        var notifications = await notificationsResponse.Content
            .ReadFromJsonAsync<List<NotificationDTO>>() ?? [];

        using var conversationRequest = AuthorizedRequest(
            HttpMethod.Get,
            $"/api/conversations/{secondary.ConversationId}/messages",
            _customerToken);
        using var conversationResponse = await _client.SendAsync(conversationRequest);

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persisted = await database.Bookings
            .Where(booking => booking.Id == secondary.BookingId)
            .Select(booking => new { booking.Status, booking.StartTime, booking.EmployeeId })
            .SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(byIdResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(listResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(visibleBookings.Any(booking => booking.Id == secondary.BookingId), Is.False);
            Assert.That(updateResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(cancelResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(scheduleResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(workDaysResponse.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(availability, Is.Empty);
            Assert.That(employees.Any(employee => employee.Id == secondary.EmployeeId), Is.False);
            Assert.That(notifications.Any(item => item.Id == secondary.NotificationId), Is.False);
            Assert.That(conversationResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(persisted.Status, Is.EqualTo(BookingStatus.Active));
            Assert.That(persisted.StartTime, Is.EqualTo(secondary.StartTime));
            Assert.That(persisted.EmployeeId, Is.EqualTo(secondary.EmployeeId));
        });
    }

    [Test]
    public async Task Elsa_booking_rejects_second_tenant_service_and_employee_relationships()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();

        using var updateRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/bookings/{_bookingId}",
            _employeeToken);
        updateRequest.Content = JsonContent.Create(new UpdateBookingDTO
        {
            ServiceId = secondary.ServiceId,
            EmployeeId = secondary.EmployeeId,
            StartTime = DateTime.Now.AddDays(85).Date.AddHours(10),
            EndTime = DateTime.Now.AddDays(85).Date.AddHours(10).AddMinutes(30)
        });
        using var updateResponse = await _client!.SendAsync(updateRequest);

        using var assignRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/bookings/{_bookingId}/employee",
            _employeeToken);
        assignRequest.Content = JsonContent.Create(new { employeeId = secondary.EmployeeId });
        using var assignResponse = await _client.SendAsync(assignRequest);

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persisted = await database.Bookings
            .Where(booking => booking.Id == _bookingId)
            .Select(booking => new { booking.ServiceId, booking.EmployeeId })
            .SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(updateResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(assignResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(persisted.ServiceId, Is.EqualTo(_serviceId));
            Assert.That(persisted.EmployeeId, Is.EqualTo(_employeeId));
        });
    }

    [Test]
    public async Task Booking_create_assigns_server_scope_to_booking_conversation_and_notification()
    {
        var startTime = DateTime.Now.AddDays(120).Date.AddHours(11);
        await EnsureElsaWorkDaysAsync(startTime);
        using var request = AuthorizedRequest(HttpMethod.Post, "/api/bookings", _customerToken);
        request.Content = JsonContent.Create(new CreateBookingDTO
        {
            UserId = _outsiderId,
            ServiceId = _serviceId,
            EmployeeId = _employeeId,
            StartTime = startTime,
            EndTime = startTime.AddMinutes(30)
        });
        using var response = await _client!.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await using var responseStream = await response.Content.ReadAsStreamAsync();
        using var responseJson = await JsonDocument.ParseAsync(responseStream);
        var createdBookingId = responseJson.RootElement.GetProperty("id").GetGuid();

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var booking = await database.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.Id == createdBookingId);
        var conversation = await database.Conversations
            .AsNoTracking()
            .SingleAsync(item => item.Id == booking.ConversationId);
        var notification = await database.Notifications
            .AsNoTracking()
            .SingleAsync(item =>
                item.BookingId == booking.Id &&
                item.Type == NotificationType.BookingConfirmation);

        Assert.Multiple(() =>
        {
            Assert.That(booking.UserId, Is.EqualTo(_customerId.ToString()));
            Assert.That(booking.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(booking.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(booking.LocationId, Is.EqualTo(_clinic.LocationId));
            Assert.That(conversation.TenantId, Is.EqualTo(booking.TenantId));
            Assert.That(conversation.OrganizationId, Is.EqualTo(booking.OrganizationId));
            Assert.That(notification.TenantId, Is.EqualTo(booking.TenantId));
            Assert.That(notification.OrganizationId, Is.EqualTo(booking.OrganizationId));
        });
    }

    [Test]
    public async Task Slot_conflict_rolls_back_the_staged_conversation_and_booking_audit()
    {
        var startTime = DateTime.Now.AddDays(121).Date.AddHours(11);
        await EnsureElsaWorkDaysAsync(startTime);

        async Task<HttpResponseMessage> CreateAsync()
        {
            var request = AuthorizedRequest(HttpMethod.Post, "/api/bookings", _customerToken);
            request.Content = JsonContent.Create(new CreateBookingDTO
            {
                ServiceId = _serviceId,
                EmployeeId = _employeeId,
                StartTime = startTime,
                EndTime = startTime.AddMinutes(30),
            });
            return await _client!.SendAsync(request);
        }

        using var first = await CreateAsync();
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        int conversationCountBefore;
        int createdAuditCountBefore;
        using (var beforeScope = _factory!.Services.CreateScope())
        {
            var database = beforeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            conversationCountBefore = await database.Conversations.CountAsync();
            createdAuditCountBefore = await database.AuditEvents
                .CountAsync(audit => audit.Action == AuditActions.BookingCreated);
        }

        using var conflicting = await CreateAsync();

        using var afterScope = _factory!.Services.CreateScope();
        var afterDatabase = afterScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var conversationCountAfter = await afterDatabase.Conversations.CountAsync();
        var createdAuditCountAfter = await afterDatabase.AuditEvents
            .CountAsync(audit => audit.Action == AuditActions.BookingCreated);
        var bookingCount = await afterDatabase.Bookings.CountAsync(booking =>
            booking.EmployeeId == _employeeId &&
            booking.StartTime == startTime &&
            booking.EndTime == startTime.AddMinutes(30));

        Assert.Multiple(() =>
        {
            Assert.That(conflicting.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(bookingCount, Is.EqualTo(1));
            Assert.That(conversationCountAfter, Is.EqualTo(conversationCountBefore),
                "den conflict-förlorande conversation-raden måste rullas tillbaka");
            Assert.That(createdAuditCountAfter, Is.EqualTo(createdAuditCountBefore),
                "ett nekat create-försök får inte lämna ett Success-auditbevis");
        });
    }

    [Test]
    public async Task Global_employee_without_location_membership_cannot_use_staff_booking_or_schedule_operations()
    {
        var email = $"unscoped-employee-{Guid.NewGuid():N}@elsabeauty.test";
        string userId;
        using (var identityScope = _factory!.Services.CreateScope())
        {
            var userManager = identityScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                FirstName = "Unscoped",
                LastName = "Employee",
                EmailConfirmed = true
            };
            var createResult = await userManager.CreateAsync(user, "IntegrationOnly123!");
            var roleResult = await userManager.AddToRoleAsync(user, "Employee");
            Assert.Multiple(() =>
            {
                Assert.That(createResult.Succeeded, Is.True);
                Assert.That(roleResult.Succeeded, Is.True);
            });
            userId = user.Id;
        }

        var token = await GenerateAccessTokenAsync(email);
        using var bookingsRequest = AuthorizedRequest(HttpMethod.Get, "/api/bookings", token);
        using var bookingsResponse = await _client!.SendAsync(bookingsRequest);

        using var scheduleRequest = AuthorizedRequest(
            HttpMethod.Put,
            $"/api/schedules/{userId}",
            token);
        scheduleRequest.Content = JsonContent.Create(Array.Empty<EmployeeScheduleDTO>());
        using var scheduleResponse = await _client.SendAsync(scheduleRequest);

        using var verificationScope = _factory.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var scheduleExists = await database.EmployeeSchedules
            .AnyAsync(item => item.EmployeeId == userId);

        Assert.Multiple(() =>
        {
            Assert.That(bookingsResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(scheduleResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(scheduleExists, Is.False);
        });
    }

    [Test]
    public async Task Explicit_internal_second_tenant_scope_can_create_and_read_its_booking_graph()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();

        using var scope = _factory!.Services.CreateScope();
        var initializer = scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>();
        initializer.Initialize(new ResolvedBusinessScope(
            secondary.TenantId,
            secondary.OrganizationId,
            secondary.LocationId,
            secondary.EmployeeId,
            TenantRole: null,
            OrganizationRole: null,
            LocationMembershipRole.Employee));

        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var startTime = secondary.StartTime.AddDays(2);
        var created = await mediator.Send(new CreateBookingCommand(new CreateBookingDTO
        {
            UserId = _customerId.ToString(),
            ServiceId = secondary.ServiceId,
            EmployeeId = secondary.EmployeeId,
            StartTime = startTime,
            EndTime = startTime.AddMinutes(30)
        }));
        var scheduleResult = await mediator.Send(new SetEmployeeScheduleCommand(
            secondary.EmployeeId,
            [
                new EmployeeScheduleDTO
                {
                    DayOfWeek = DayOfWeek.Tuesday,
                    StartTime = TimeSpan.FromHours(10),
                    EndTime = TimeSpan.FromHours(16)
                }
            ]));
        var visibleBookings = await mediator.Send(new GetAllBookingsQuery());
        var visibleEmployees = await mediator.Send(new GetEmployeesQuery());

        Assert.That(created.Successful, Is.True, created.Error);

        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persisted = await database.Bookings
            .AsNoTracking()
            .SingleAsync(item => item.Id == created.Data!.Id);
        var conversation = await database.Conversations
            .AsNoTracking()
            .SingleAsync(item => item.Id == persisted.ConversationId);
        var notification = await database.Notifications
            .AsNoTracking()
            .SingleAsync(item =>
                item.BookingId == persisted.Id &&
                item.Type == NotificationType.BookingConfirmation);
        var scheduleScope = await database.EmployeeSchedules
            .AsNoTracking()
            .Where(item => item.EmployeeId == secondary.EmployeeId)
            .Select(item => new { item.TenantId, item.OrganizationId, item.LocationId })
            .SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(scheduleResult.Successful, Is.True, scheduleResult.Error);
            Assert.That(visibleBookings.Any(item => item.Id == persisted.Id), Is.True);
            Assert.That(visibleBookings.Any(item => item.Id == _bookingId), Is.False);
            Assert.That(visibleEmployees.Select(item => item.Id), Is.EquivalentTo(new[] { secondary.EmployeeId }));
            Assert.That(persisted.TenantId, Is.EqualTo(secondary.TenantId));
            Assert.That(persisted.OrganizationId, Is.EqualTo(secondary.OrganizationId));
            Assert.That(persisted.LocationId, Is.EqualTo(secondary.LocationId));
            Assert.That(conversation.TenantId, Is.EqualTo(secondary.TenantId));
            Assert.That(conversation.OrganizationId, Is.EqualTo(secondary.OrganizationId));
            Assert.That(notification.TenantId, Is.EqualTo(secondary.TenantId));
            Assert.That(notification.OrganizationId, Is.EqualTo(secondary.OrganizationId));
            Assert.That(scheduleScope.TenantId, Is.EqualTo(secondary.TenantId));
            Assert.That(scheduleScope.OrganizationId, Is.EqualTo(secondary.OrganizationId));
            Assert.That(scheduleScope.LocationId, Is.EqualTo(secondary.LocationId));
        });
    }

    [Test]
    public async Task Work_day_break_roundtrip_persists_and_availability_excludes_lunch()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();

        using var scope = _factory!.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>()
            .Initialize(new ResolvedBusinessScope(
                secondary.TenantId,
                secondary.OrganizationId,
                secondary.LocationId,
                secondary.EmployeeId,
                TenantRole: null,
                OrganizationRole: null,
                LocationMembershipRole.Employee));
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        // Ersätt en av scenariots arbetsdagar med samma fönster + lunchrast 12–13.
        var breakDay = secondary.WorkDay.AddDays(6);
        var setResult = await mediator.Send(new Application_Layer.Commands.WorkDayCommands
            .SetWorkDays.SetWorkDaysCommand
        {
            EmployeeId = secondary.EmployeeId,
            Dto = new SetWorkDaysDTO
            {
                From = breakDay.ToString("yyyy-MM-dd"),
                To = breakDay.ToString("yyyy-MM-dd"),
                WorkDays =
                [
                    new EmployeeWorkDayDTO
                    {
                        Date = breakDay.ToString("yyyy-MM-dd"),
                        StartTime = "09:00:00",
                        EndTime = "17:00:00",
                        BreakStart = "12:00:00",
                        BreakEnd = "13:00:00",
                    },
                ],
            },
        });
        Assert.That(setResult.Successful, Is.True, setResult.Error);

        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var persisted = await database.EmployeeWorkDays
            .AsNoTracking()
            .SingleAsync(workDay =>
                workDay.EmployeeId == secondary.EmployeeId && workDay.Date == breakDay);

        var slots = await mediator.Send(new Application_Layer.Queries.BookingQueries
            .GetAvailableTimeSlots.GetAvailableTimeSlotsQuery(
                secondary.ServiceId,
                secondary.EmployeeId,
                breakDay.ToDateTime(TimeOnly.MinValue)));
        var daySlots = slots
            .Single(slot => DateOnly.FromDateTime(slot.Date) == breakDay)
            .AvailableSlots;
        var noon = breakDay.ToDateTime(new TimeOnly(12, 0));
        var afterBreak = breakDay.ToDateTime(new TimeOnly(13, 0));

        Assert.Multiple(() =>
        {
            Assert.That(persisted.BreakStart, Is.EqualTo(TimeSpan.FromHours(12)));
            Assert.That(persisted.BreakEnd, Is.EqualTo(TimeSpan.FromHours(13)));
            Assert.That(daySlots.Single(slot => slot.StartTime == noon).IsAvailable, Is.False,
                "lunchslotten ska inte erbjudas");
            Assert.That(daySlots.Single(slot => slot.StartTime == afterBreak).IsAvailable, Is.True,
                "slotten direkt efter rasten ska erbjudas");
        });
    }

    [Test]
    public async Task Eligibility_grant_and_revoke_roundtrip_persists_scope_and_mandatory_audit()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();

        using var scope = _factory!.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>()
            .Initialize(new ResolvedBusinessScope(
                secondary.TenantId,
                secondary.OrganizationId,
                secondary.LocationId,
                "eligibility-manager-1",
                TenantRole: null,
                OrganizationMembershipRole.Administrator,
                LocationRole: null));
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var repository = scope.ServiceProvider
            .GetRequiredService<IEmployeeServiceEligibilityRepository>();

        // Scenariot seedar redan employee×service — återkalla först, verifiera, ge tillbaka.
        var revoked = await mediator.Send(new Application_Layer.Commands.EligibilityCommands
            .RevokeServiceEligibility.RevokeServiceEligibilityCommand(
                secondary.EmployeeId, secondary.ServiceId));
        var eligibleAfterRevoke = await repository.IsEligibleAsync(secondary.EmployeeId, secondary.ServiceId);

        var granted = await mediator.Send(new Application_Layer.Commands.EligibilityCommands
            .GrantServiceEligibility.GrantServiceEligibilityCommand(
                secondary.EmployeeId, secondary.ServiceId));
        var eligibleAfterGrant = await repository.IsEligibleAsync(secondary.EmployeeId, secondary.ServiceId);

        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var auditRows = await database.AuditEvents
            .AsNoTracking()
            .Where(item =>
                item.TargetType == "EmployeeServiceEligibility" &&
                item.TargetId == secondary.EmployeeId)
            .OrderBy(item => item.OccurredAtUtc)
            .ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(revoked.Successful, Is.True, revoked.Error);
            Assert.That(eligibleAfterRevoke, Is.False, "revoke ska göra paret obokningsbart");
            Assert.That(granted.Successful, Is.True, granted.Error);
            Assert.That(eligibleAfterGrant, Is.True, "re-grant ska fungera trots historikraden");
            Assert.That(auditRows.Select(row => row.Action),
                Is.EqualTo(new[] { "eligibility.revoked", "eligibility.granted" }));
            foreach (var row in auditRows)
            {
                Assert.That(row.TenantId, Is.EqualTo(secondary.TenantId));
                Assert.That(row.LocationId, Is.EqualTo(secondary.LocationId));
                Assert.That(row.ActorId, Is.EqualTo("eligibility-manager-1"));
                Assert.That(row.Outcome, Is.EqualTo(AuditOutcome.Success));
                Assert.That(row.Metadata, Does.Contain(secondary.ServiceId.ToString()));
            }
        });
    }

    [Test]
    public async Task Seeded_elsa_employee_is_eligible_for_seeded_services_and_foreign_scope_is_not()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();

        using var elsaScope = _factory!.Services.CreateScope();
        elsaScope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>()
            .Initialize(new ResolvedBusinessScope(
                _clinic.TenantId,
                _clinic.OrganizationId,
                _clinic.LocationId,
                UserId: null, null, null, null));
        var elsaEligibility = elsaScope.ServiceProvider
            .GetRequiredService<IEmployeeServiceEligibilityRepository>();

        using var secondaryScope = _factory.Services.CreateScope();
        secondaryScope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>()
            .Initialize(new ResolvedBusinessScope(
                secondary.TenantId,
                secondary.OrganizationId,
                secondary.LocationId,
                UserId: null, null, null, null));
        var secondaryEligibility = secondaryScope.ServiceProvider
            .GetRequiredService<IEmployeeServiceEligibilityRepository>();

        var elsaPairInElsaScope = await elsaEligibility.IsEligibleAsync(_employeeId, _serviceId);
        var elsaPairInForeignScope = await secondaryEligibility.IsEligibleAsync(_employeeId, _serviceId);
        var foreignPairInElsaScope = await elsaEligibility.IsEligibleAsync(secondary.EmployeeId, secondary.ServiceId);
        var foreignPairInOwnScope = await secondaryEligibility.IsEligibleAsync(secondary.EmployeeId, secondary.ServiceId);

        Assert.Multiple(() =>
        {
            // Seeder-backfillen: Elsas anställda är bokningsbara för Elsas behandlingar.
            Assert.That(elsaPairInElsaScope, Is.True,
                "seedad Elsa-anställd ska vara eligible för seedad behandling");
            // Scopet styr: samma par är inte eligible sett från en annan tenant,
            // och andra tenantens par syns inte från Elsa.
            Assert.That(elsaPairInForeignScope, Is.False);
            Assert.That(foreignPairInElsaScope, Is.False);
            Assert.That(foreignPairInOwnScope, Is.True);
        });
    }

    [Test]
    public async Task Report_csv_export_over_http_writes_mandatory_export_audit_row()
    {
        var adminToken = await GenerateAccessTokenAsync("admin@elsabeauty.se");

        using var exportRequest = AuthorizedRequest(
            HttpMethod.Get,
            "/api/bookings/report/csv?from=2026-01-01&to=2026-01-07",
            adminToken);
        using var exportResponse = await _client!.SendAsync(exportRequest);

        Assert.That(exportResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var verificationScope = _factory!.Services.CreateScope();
        var database = verificationScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var userManager = verificationScope.ServiceProvider
            .GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await userManager.FindByEmailAsync("admin@elsabeauty.se")
            ?? throw new InvalidOperationException("Seeded admin missing.");

        var exportRow = await database.AuditEvents
            .AsNoTracking()
            .SingleAsync(item =>
                item.Action == "report.exported" &&
                item.TargetId == "2026-01-01..2026-01-07");

        Assert.Multiple(() =>
        {
            Assert.That(exportRow.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(exportRow.ActorType, Is.EqualTo(AuditActorType.User));
            Assert.That(exportRow.ActorId, Is.EqualTo(admin.Id));
            Assert.That(exportRow.TenantId, Is.EqualTo(_clinic.TenantId));
            Assert.That(exportRow.OrganizationId, Is.EqualTo(_clinic.OrganizationId));
            Assert.That(exportRow.LocationId, Is.EqualTo(_clinic.LocationId));
            Assert.That(exportRow.TargetType, Is.EqualTo("BookingsReport"));
        });
    }

    [Test]
    public async Task Booking_mutations_write_audit_rows_carrying_the_executing_scopes_tenant()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();

        using var scope = _factory!.Services.CreateScope();
        var initializer = scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>();
        initializer.Initialize(new ResolvedBusinessScope(
            secondary.TenantId,
            secondary.OrganizationId,
            secondary.LocationId,
            secondary.EmployeeId,
            TenantRole: null,
            OrganizationRole: null,
            LocationMembershipRole.Employee));

        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var startTime = secondary.StartTime.AddDays(4);
        var created = await mediator.Send(new CreateBookingCommand(new CreateBookingDTO
        {
            UserId = _customerId.ToString(),
            ServiceId = secondary.ServiceId,
            EmployeeId = secondary.EmployeeId,
            StartTime = startTime,
            EndTime = startTime.AddMinutes(30)
        }));
        Assert.That(created.Successful, Is.True, created.Error);

        var cancelled = await mediator.Send(new CancelBookingCommand(
            created.Data!.Id,
            secondary.EmployeeId,
            CanManageBooking: true));
        Assert.That(cancelled.Successful, Is.True, cancelled.Error);

        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var targetId = created.Data.Id.ToString();
        var auditRows = await database.AuditEvents
            .AsNoTracking()
            .Where(item => item.TargetId == targetId)
            .OrderBy(item => item.OccurredAtUtc)
            .ToListAsync();

        Assert.That(auditRows.Select(item => item.Action),
            Is.EqualTo(new[] { "booking.created", "booking.cancelled" }));
        Assert.Multiple(() =>
        {
            foreach (var row in auditRows)
            {
                Assert.That(row.TenantId, Is.EqualTo(secondary.TenantId));
                Assert.That(row.OrganizationId, Is.EqualTo(secondary.OrganizationId));
                Assert.That(row.LocationId, Is.EqualTo(secondary.LocationId));
                Assert.That(row.ActorType, Is.EqualTo(AuditActorType.User));
                Assert.That(row.ActorId, Is.EqualTo(secondary.EmployeeId));
                Assert.That(row.TargetType, Is.EqualTo("Booking"));
                Assert.That(row.Outcome, Is.EqualTo(AuditOutcome.Success));
                Assert.That(row.OccurredAtUtc, Is.Not.EqualTo(default(DateTime)));
            }
        });
    }

    [Test]
    public async Task Reminder_query_and_marking_are_constrained_to_execution_scope()
    {
        var secondary = await SeedSecondaryBookingScenarioAsync();
        var now = SwedishTime.Now;
        var elsaBookingId = Guid.NewGuid();
        var secondaryBookingId = Guid.NewGuid();

        using (var seedScope = _factory!.Services.CreateScope())
        {
            var database = seedScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            database.Bookings.AddRange(
                new BookingModel
                {
                    Id = elsaBookingId,
                    TenantId = _clinic.TenantId,
                    OrganizationId = _clinic.OrganizationId,
                    LocationId = _clinic.LocationId,
                    UserId = _customerId.ToString(),
                    ServiceId = _serviceId,
                    StartTime = now.AddHours(1),
                    EndTime = now.AddHours(1).AddMinutes(30),
                    Status = BookingStatus.Active
                },
                new BookingModel
                {
                    Id = secondaryBookingId,
                    TenantId = secondary.TenantId,
                    OrganizationId = secondary.OrganizationId,
                    LocationId = secondary.LocationId,
                    UserId = _customerId.ToString(),
                    ServiceId = secondary.ServiceId,
                    StartTime = now.AddHours(1),
                    EndTime = now.AddHours(1).AddMinutes(30),
                    Status = BookingStatus.Active
                });
            await database.SaveChangesAsync();
        }

        using (var executionScope = _factory!.Services.CreateScope())
        {
            executionScope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>()
                .Initialize(new ResolvedBusinessScope(
                    secondary.TenantId,
                    secondary.OrganizationId,
                    secondary.LocationId,
                    UserId: null,
                    TenantRole: null,
                    OrganizationRole: null,
                    LocationRole: null));
            var repository = executionScope.ServiceProvider.GetRequiredService<IBookingRepository>();

            var due = await repository.GetDueForReminderAsync(now, now.AddHours(2));
            await repository.MarkReminderSentAsync(elsaBookingId, now, now.AddHours(1));
            await repository.MarkReminderSentAsync(secondaryBookingId, now, now.AddHours(1));

            Assert.Multiple(() =>
            {
                Assert.That(due.Any(booking => booking.Id == secondaryBookingId), Is.True);
                Assert.That(due.Any(booking => booking.Id == elsaBookingId), Is.False);
            });
        }

        using var verificationScope = _factory!.Services.CreateScope();
        var verificationDatabase = verificationScope.ServiceProvider
            .GetRequiredService<ElsaBeautyDbContext>();
        var reminderState = await verificationDatabase.Bookings
            .Where(booking => booking.Id == elsaBookingId || booking.Id == secondaryBookingId)
            .ToDictionaryAsync(booking => booking.Id, booking => booking.ReminderSentAt);

        Assert.Multiple(() =>
        {
            Assert.That(reminderState[elsaBookingId], Is.Null);
            Assert.That(reminderState[secondaryBookingId], Is.EqualTo(now));
        });
    }

    // ADR 0013: bokningsskapande kräver nu en konkret arbetsdag — seeda en
    // Elsa-arbetsdag (9–17) för fixture-anställda på de datum testerna bokar.
    private async Task EnsureElsaWorkDaysAsync(params DateTime[] dates)
    {
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        foreach (var date in dates)
        {
            var dateOnly = DateOnly.FromDateTime(date);
            if (await database.EmployeeWorkDays.AnyAsync(workDay =>
                    workDay.EmployeeId == _employeeId && workDay.Date == dateOnly))
            {
                continue;
            }

            database.EmployeeWorkDays.Add(new EmployeeWorkDayModel
            {
                Id = Guid.NewGuid(),
                TenantId = _clinic.TenantId,
                OrganizationId = _clinic.OrganizationId,
                LocationId = _clinic.LocationId,
                EmployeeId = _employeeId,
                Date = dateOnly,
                StartTime = TimeSpan.FromHours(9),
                EndTime = TimeSpan.FromHours(17)
            });
        }

        await database.SaveChangesAsync();
    }

    private async Task<SecondaryBookingScenario> SeedSecondaryBookingScenarioAsync()
    {
        var catalog = await SeedSecondaryCatalogAsync();
        using var scope = _factory!.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var customer = await userManager.FindByEmailAsync("customer@elsabeauty.se")
            ?? throw new InvalidOperationException("The expected seeded customer was not created.");

        var suffix = Guid.NewGuid().ToString("N");
        var employee = new ApplicationUser
        {
            UserName = $"secondary-employee-{suffix}@elsabeauty.test",
            Email = $"secondary-employee-{suffix}@elsabeauty.test",
            FirstName = "Secondary",
            LastName = "Employee",
            EmailConfirmed = true
        };
        var createResult = await userManager.CreateAsync(employee, "IntegrationOnly123!");
        var roleResult = await userManager.AddToRoleAsync(employee, "Employee");
        if (!createResult.Succeeded || !roleResult.Succeeded)
        {
            throw new InvalidOperationException("Could not create the secondary employee fixture.");
        }

        var createdAt = DateTime.UtcNow;
        var workDay = DateOnly.FromDateTime(DateTime.Now.AddDays(95));
        var startTime = workDay.ToDateTime(new TimeOnly(10, 0));
        var conversationId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var notificationId = Guid.NewGuid();

        database.LocationMemberships.Add(new LocationMembershipModel
        {
            Id = Guid.NewGuid(),
            TenantId = catalog.TenantId,
            OrganizationId = catalog.OrganizationId,
            LocationId = catalog.LocationId,
            UserId = employee.Id,
            Role = LocationMembershipRole.Employee,
            IsActive = true,
            CreatedAt = createdAt
        });
        database.EmployeeServiceEligibilities.Add(new EmployeeServiceEligibilityModel
        {
            Id = Guid.NewGuid(),
            TenantId = catalog.TenantId,
            OrganizationId = catalog.OrganizationId,
            LocationId = catalog.LocationId,
            EmployeeId = employee.Id,
            ServiceId = catalog.ServiceId,
            IsActive = true,
            CreatedAt = createdAt
        });
        database.EmployeeSchedules.Add(new EmployeeScheduleModel
        {
            Id = Guid.NewGuid(),
            TenantId = catalog.TenantId,
            OrganizationId = catalog.OrganizationId,
            LocationId = catalog.LocationId,
            EmployeeId = employee.Id,
            DayOfWeek = workDay.DayOfWeek,
            StartTime = TimeSpan.FromHours(9),
            EndTime = TimeSpan.FromHours(17)
        });
        // ADR 0013: bokningsflödena kräver arbetsdagar — täck workDay..+7 så
        // testernas AddDays(2)/(4)-bokningar ligger inom arbetstid.
        for (var offset = 0; offset <= 7; offset++)
        {
            database.EmployeeWorkDays.Add(new EmployeeWorkDayModel
            {
                Id = Guid.NewGuid(),
                TenantId = catalog.TenantId,
                OrganizationId = catalog.OrganizationId,
                LocationId = catalog.LocationId,
                EmployeeId = employee.Id,
                Date = workDay.AddDays(offset),
                StartTime = TimeSpan.FromHours(9),
                EndTime = TimeSpan.FromHours(17)
            });
        }
        database.Conversations.Add(new ConversationModel
        {
            Id = conversationId,
            TenantId = catalog.TenantId,
            OrganizationId = catalog.OrganizationId,
            ParticipantIds = [Guid.Parse(customer.Id), Guid.Parse(employee.Id)],
            CreatedAt = createdAt,
            Messages =
            [
                new MessageModel
                {
                    Id = Guid.NewGuid(),
                    ConversationId = conversationId,
                    SenderId = Guid.Parse(employee.Id),
                    Content = "Secondary tenant message",
                    SentAt = createdAt
                }
            ]
        });
        database.Bookings.Add(new BookingModel
        {
            Id = bookingId,
            TenantId = catalog.TenantId,
            OrganizationId = catalog.OrganizationId,
            LocationId = catalog.LocationId,
            UserId = customer.Id,
            EmployeeId = employee.Id,
            ServiceId = catalog.ServiceId,
            ConversationId = conversationId,
            StartTime = startTime,
            EndTime = startTime.AddMinutes(30),
            Status = BookingStatus.Active
        });
        database.Notifications.Add(new NotificationModel
        {
            Id = notificationId,
            TenantId = catalog.TenantId,
            OrganizationId = catalog.OrganizationId,
            UserId = customer.Id,
            Title = "Secondary notification",
            Message = "Must remain isolated.",
            CreatedAt = createdAt,
            Type = NotificationType.BookingConfirmation,
            BookingId = bookingId
        });
        await database.SaveChangesAsync();

        return new SecondaryBookingScenario(
            catalog.TenantId,
            catalog.OrganizationId,
            catalog.LocationId,
            catalog.ServiceId,
            employee.Id,
            bookingId,
            conversationId,
            notificationId,
            workDay,
            startTime);
    }

    private sealed record SecondaryBookingScenario(
        Guid TenantId,
        Guid OrganizationId,
        Guid LocationId,
        Guid ServiceId,
        string EmployeeId,
        Guid BookingId,
        Guid ConversationId,
        Guid NotificationId,
        DateOnly WorkDay,
        DateTime StartTime);
}
