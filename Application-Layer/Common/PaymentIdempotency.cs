namespace Application_Layer.Common;

/// <summary>
/// ADR 0005: idempotensnycklar prefixas med klinikens anslutna konto. Stripe
/// scopar visserligen nycklar per konto, men prefixet gör nyckeln entydig även
/// i våra egna loggar och skyddar om ett konto någon gång byts ut.
/// </summary>
public static class PaymentIdempotency
{
    public static string Key(string connectedAccountId, string purpose) =>
        $"{connectedAccountId}:{purpose}";
}
