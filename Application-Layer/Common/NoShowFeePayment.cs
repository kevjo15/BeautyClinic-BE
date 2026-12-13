namespace Application_Layer.Common;

public static class NoShowFeePayment
{
    public const string Purpose = "no_show_fee";

    // The old charge path stamped exactly bookingId. A normal booking payment
    // must never be interpreted as a fee just because it also names a booking.
    public static bool IsFee(IReadOnlyDictionary<string, string> metadata) =>
        metadata.TryGetValue("purpose", out var purpose) && purpose == Purpose ||
        metadata.Count == 1 && metadata.ContainsKey("bookingId");
}
