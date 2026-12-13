namespace Application_Layer.Common;

/// <summary>
/// Hur envist ett misslyckat utskick görs om. Värdena är produktbeslut: ett mejl
/// om en bokning är värdelöst långt efter besöket, så kön ger upp hellre än
/// försöker i evighet.
/// </summary>
public static class OutboxRetryPolicy
{
    /// <summary>Efter fem försök läggs raden åt sidan som misslyckad.</summary>
    public const int MaxAttempts = 5;

    /// <summary>
    /// Väntetiden växer: 1, 5, 15, 60 minuter. Ett kort avbrott hos leverantören
    /// löses av det första försöket; ett långt kräver inte att vi hamrar på.
    /// </summary>
    public static TimeSpan DelayBeforeAttempt(int attemptCount) => attemptCount switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(5),
        3 => TimeSpan.FromMinutes(15),
        _ => TimeSpan.FromMinutes(60),
    };
}
