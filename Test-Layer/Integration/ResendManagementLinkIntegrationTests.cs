using System.Net;
using System.Net.Http.Json;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

/// <summary>
/// Hanteringstoken lämnar servern bara i mejlet. Går mejlet förlorat har gästen
/// ingen väg tillbaka till sin egen bokning, så den här vägen utfärdar en ny
/// länk. Testerna skyddar det som gör vägen farlig: att den mejlar till en
/// adress som anges av vem som helst.
/// </summary>
public sealed partial class ConversationTransportIntegrationTests
{
    private const string ResendUrl = "/api/public/bookings/manage/resend";

    /// <summary>
    /// Varje bokning behöver en egen tid. Alla tester delar databas och
    /// medarbetare, så en gemensam tid gör att den andra bokningen krockar med
    /// den första och testet faller enbart på grund av körordningen.
    /// </summary>
    private static int _resendBookingDayOffset;

    /// <summary>
    /// Det viktigaste testet. Svaret får inte skilja sig mellan en adress som
    /// har bokningar och en som inte har det — annars är endpointen ett sätt att
    /// ta reda på vilka som är kunder hos kliniken.
    /// </summary>
    [Test]
    public async Task The_answer_never_reveals_whether_an_address_has_bookings()
    {
        var client = _client!;
        var guestEmail = await CreateGuestBookingForResendAsync();

        using var knownResponse = await client.PostAsJsonAsync(
            ResendUrl, new { email = guestEmail });
        var knownBody = await knownResponse.Content.ReadAsStringAsync();

        using var unknownResponse = await client.PostAsJsonAsync(
            ResendUrl, new { email = $"ingen-{Guid.NewGuid():N}@example.test" });
        var unknownBody = await unknownResponse.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(knownResponse.StatusCode, Is.EqualTo(unknownResponse.StatusCode));
            Assert.That(knownBody, Is.EqualTo(unknownBody));

            // Svaret får inte heller bära bokningens innehåll.
            Assert.That(knownBody, Does.Not.Contain(guestEmail));
            Assert.That(knownBody, Does.Not.Contain("token"));
        });
    }

    /// <summary>
    /// Den nya länken måste faktiskt fungera — annars har vi bara skickat ett
    /// mejl som ser hjälpsamt ut.
    /// </summary>
    [Test]
    public async Task A_resent_link_opens_the_booking_it_belongs_to()
    {
        var client = _client!;
        var guestEmail = await CreateGuestBookingForResendAsync();
        var originalToken = _factory!.GuestEmails.LastManagementToken;

        using var response = await client.PostAsJsonAsync(ResendUrl, new { email = guestEmail });

        var resent = _factory.GuestEmails.LastResentLinks;
        var newToken = resent.Count == 1 ? resent[0].ManagementToken : null;

        using var newLinkRequest = AuthorizedRequest(
            HttpMethod.Get, "/api/public/bookings/manage", null);
        newLinkRequest.Headers.Remove("Authorization");
        newLinkRequest.Headers.TryAddWithoutValidation("Authorization", $"BookingToken {newToken}");
        using var newLinkResponse = await client.SendAsync(newLinkRequest);
        var booking = await newLinkResponse.Content.ReadFromJsonAsync<GuestBookingDTO>();

        // Den gamla länken lever kvar. En kund som hittar det ursprungliga
        // mejlet ska inte mötas av en död länk.
        using var oldLinkRequest = new HttpRequestMessage(
            HttpMethod.Get, "/api/public/bookings/manage");
        oldLinkRequest.Headers.TryAddWithoutValidation(
            "Authorization", $"BookingToken {originalToken}");
        using var oldLinkResponse = await client.SendAsync(oldLinkRequest);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(_factory.GuestEmails.ResendCount, Is.GreaterThan(0));
            Assert.That(newToken, Is.Not.Null.And.Not.EqualTo(originalToken));
            Assert.That(newLinkResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(booking, Is.Not.Null);
            Assert.That(oldLinkResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            // Mejlet går till adressen som bokade, aldrig till en annan.
            Assert.That(_factory.GuestEmails.LastResendRecipient, Is.EqualTo(guestEmail));
        });
    }

    /// <summary>
    /// En kund med konto hanterar sina tider i appen. Hon ska inte kunna be om
    /// en länk som kringgår inloggningen.
    /// </summary>
    [Test]
    public async Task An_account_holders_booking_never_produces_a_link()
    {
        var client = _client!;
        var accountEmail = "customer@elsabeauty.se";

        var before = _factory!.GuestEmails.ResendCount;
        using var response = await client.PostAsJsonAsync(ResendUrl, new { email = accountEmail });

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(_factory.GuestEmails.ResendCount, Is.EqualTo(before),
                "En bokning med inloggad ägare får inte ge en gästlänk.");
        });
    }

    [TestCase("")]
    [TestCase("inte-en-adress")]
    public async Task A_malformed_address_is_rejected_without_sending_anything(string email)
    {
        var before = _factory!.GuestEmails.ResendCount;
        using var response = await _client!.PostAsJsonAsync(ResendUrl, new { email });

        Assert.Multiple(() =>
        {
            // Formatet får avvisas: det avslöjar inget om vem som är kund.
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(_factory.GuestEmails.ResendCount, Is.EqualTo(before));
        });
    }

    /// <summary>
    /// En bokning som redan varit får ingen ny länk — det finns inget kvar att
    /// hantera, och att mejla den vore att sprida en token i onödan.
    /// </summary>
    [Test]
    public async Task A_visit_that_has_already_happened_produces_no_link()
    {
        var client = _client!;
        var guestEmail = await CreateGuestBookingForResendAsync();

        using (var arrangeScope = _factory!.Services.CreateScope())
        {
            var database = arrangeScope.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            // Exakt den bokning testet självt skapade, hittad via sin unika
            // adress. Att plocka "senaste gästbokningen" flyttade en annan tests
            // data bakåt i tiden och gjorde hela sviten ordningsberoende.
            var normalized = CustomerContact.NormalizeEmail(guestEmail);
            var booking = await database.Bookings.SingleAsync(item =>
                item.CustomerRecordId != null &&
                database.CustomerRecords.Any(customer =>
                    customer.Id == item.CustomerRecordId &&
                    customer.NormalizedEmail == normalized));
            booking.StartTime = DateTime.Now.AddDays(-3);
            booking.EndTime = booking.StartTime.AddMinutes(30);
            await database.SaveChangesAsync();
        }

        var before = _factory.GuestEmails.ResendCount;
        using var response = await client.PostAsJsonAsync(ResendUrl, new { email = guestEmail });

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(_factory.GuestEmails.ResendCount, Is.EqualTo(before));
        });
    }

    /// <summary>
    /// Skapar en riktig gästbokning genom hela det publika flödet, så testerna
    /// bygger på samma väg som en kund tar.
    /// </summary>
    private async Task<string> CreateGuestBookingForResendAsync()
    {
        var client = _client!;
        var email = $"gast-{Guid.NewGuid():N}@example.test";
        // Långt fram i tiden och med en arbetsdag säkrad, så testet inte beror på
        // när det körs — och en egen dag per bokning, så det inte beror på i
        // vilken ordning testerna körs.
        var day = 160 + Interlocked.Increment(ref _resendBookingDayOffset);
        var start = DateTime.Now.AddDays(day).Date.AddHours(10);
        await EnsureElsaWorkDaysAsync(start);

        using var startResponse = await client.PostAsJsonAsync(
            "/api/public/booking-sessions",
            new
            {
                serviceId = _serviceId,
                employeeId = _employeeId,
                startTime = start,
                contact = new
                {
                    firstName = "Gäst",
                    lastName = "Gästsson",
                    email,
                    phoneNumber = "0701234567",
                },
            });
        var session = await startResponse.Content.ReadFromJsonAsync<GuestBookingSessionDTO>();

        using var verifyResponse = await client.PostAsJsonAsync(
            $"/api/public/booking-sessions/{session!.SessionId}/verify",
            new { code = _factory!.GuestEmails.LastCode });
        verifyResponse.EnsureSuccessStatusCode();

        using var bookResponse = await client.PostAsJsonAsync(
            $"/api/public/booking-sessions/{session.SessionId}/book", new { });
        bookResponse.EnsureSuccessStatusCode();

        return email;
    }
}
