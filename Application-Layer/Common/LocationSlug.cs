using System.Globalization;
using System.Text;

namespace Application_Layer.Common;

/// <summary>
/// Platsens slug är dess publika adress: <c>salong.se/salonger/majorna</c>.
///
/// Prefixet <c>/salonger</c> är ett medvetet val. Utan det skulle platser dela
/// namnrum med applikationens egna sidor, och en sida som läggs till senare
/// kunde göra en befintlig filials adress onåbar — ett fel som drabbar kliniken
/// och som ingen kompilator kan varna för, eftersom sidorna bor i ett annat
/// repository. Med prefixet kan krocken inte uppstå.
///
/// <para><b>Villkoret för att det ska hålla:</b> under <c>/salonger</c> får det
/// aldrig finnas något annat än <c>:slug</c> och dess undersidor. En framtida
/// översiktssida hör hemma på <c>/salonger-karta</c>, inte
/// <c>/salonger/karta</c>.</para>
/// </summary>
public static class LocationSlug
{
    public const int MaxLength = 80;

    /// <summary>
    /// Kundvänd text: adressen är klinikens egen, så felet ska gå att åtgärda
    /// utan att förstå hur systemet fungerar.
    /// </summary>
    public const string TakenMessage =
        "Adressen används redan av en annan plats. Välj en annan.";

    /// <summary>
    /// Formatet en administratör får skriva för hand: gemener, siffror och
    /// bindestreck. Allt annat gör adressen svår att säga och riskerar att
    /// kodas om i webbläsaren.
    /// </summary>
    public static bool IsWellFormed(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug) || slug.Length > MaxLength)
        {
            return false;
        }

        if (slug.StartsWith('-') || slug.EndsWith('-') || slug.Contains("--"))
        {
            return false;
        }

        return slug.All(character =>
            char.IsAsciiDigit(character) ||
            (char.IsAsciiLetter(character) && char.IsLower(character)) ||
            character == '-');
    }

    /// <summary>
    /// Gör en läsbar slug av ett platsnamn. "Majorna" blir "majorna", inte
    /// "majorna-a1b2c3d4" — adressen ska gå att säga i telefon.
    /// </summary>
    public static string FromName(string? name)
    {
        var normalized = (name ?? string.Empty)
            .Trim()
            .ToLowerInvariant()
            .Normalize(NormalizationForm.FormD);

        var builder = new StringBuilder();
        var previousDash = false;
        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(character);
                previousDash = false;
            }
            else if (!previousDash && builder.Length > 0)
            {
                builder.Append('-');
                previousDash = true;
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
        {
            slug = "plats";
        }

        return slug[..Math.Min(slug.Length, MaxLength)];
    }

    /// <summary>
    /// Hittar en ledig slug ur ett platsnamn. Används bara när administratören
    /// inte skrivit en egen adress — ett upptaget namn får ett räknande suffix
    /// i stället för ett fel hon inte kan åtgärda, eftersom hon aldrig bad om
    /// den adressen.
    /// </summary>
    public static async Task<string> ReserveAsync(
        string? name,
        Func<string, CancellationToken, Task<bool>> isTaken,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isTaken);

        var baseSlug = FromName(name);

        for (var attempt = 1; attempt <= 50; attempt++)
        {
            var candidate = attempt == 1 ? baseSlug : Append(baseSlug, attempt);

            if (!await isTaken(candidate, cancellationToken))
            {
                return candidate;
            }
        }

        // Femtio krockar på samma namn är inte en verklig klinik. Ett slumpat
        // suffix är fortfarande bättre än att vägra skapa platsen.
        return Append(baseSlug, Random.Shared.Next(1000, 9999));
    }

    private static string Append(string baseSlug, int suffix)
    {
        var tail = $"-{suffix}";
        var room = MaxLength - tail.Length;
        return string.Concat(baseSlug[..Math.Min(baseSlug.Length, room)], tail);
    }
}
