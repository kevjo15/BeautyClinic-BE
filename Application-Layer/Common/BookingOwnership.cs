using Application_Layer.Interfaces;
using Domain_Layer.Models;

namespace Application_Layer.Common;

/// <summary>
/// Vem som äger en bokning som kund. Regeln finns på ett ställe så att
/// avbokning och ombokning aldrig kan glida isär — en kund som får avboka
/// ska också få flytta samma tid.
/// </summary>
public static class BookingOwnership
{
    public static async Task<bool> IsOwnedByAsync(
        BookingModel booking,
        string? requestingUserId,
        ICustomerRecordRepository customers)
    {
        // En bokning utan Identity-ägare får aldrig matcha en anropare utan ID:
        // null == null skulle annars ge åtkomst.
        if (string.IsNullOrWhiteSpace(requestingUserId))
        {
            return false;
        }

        if (booking.UserId == requestingUserId)
        {
            return true;
        }

        if (booking.CustomerRecordId is null)
        {
            return false;
        }

        // ADR 0022: den uttryckliga kontokopplingen är enda vägen till en
        // bokning som ägs av en organisationsägd kundpost.
        var linked = await customers.GetLinkedRecordAsync(requestingUserId);
        return linked is not null && linked.Id == booking.CustomerRecordId;
    }
}
