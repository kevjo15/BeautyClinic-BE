using System.Net.Mail;

namespace Application_Layer.Common;

/// <summary>
/// Delad normalisering för organisationsägda kundposter. Reception (ADR 0021)
/// och gästbokning (ADR 0022) måste normalisera identiskt — annars kan samma
/// person matchas i det ena flödet men inte i det andra.
/// </summary>
public static class CustomerContact
{
    public const int MaxEmailLength = 254;
    public const int MaxPhoneLength = 32;
    public const int MaxNameLength = 100;

    public static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static bool IsValidName(string? value) =>
        value is not null && value.Length is >= 1 and <= MaxNameLength;

    public static bool IsValidEmail(string email) =>
        email.Length <= MaxEmailLength &&
        MailAddress.TryCreate(email, out var parsed) &&
        string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeEmail(string email) => email.ToUpperInvariant();

    /// <summary>Null när numret inte är rimligt; anroparen avgör om det är ett fel.</summary>
    public static string? NormalizePhone(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var normalized = new string(value.Where(character =>
            char.IsDigit(character) || character == '+').ToArray());
        var digitCount = normalized.Count(char.IsDigit);
        return digitCount is >= 7 and <= 15 &&
               normalized.Count(character => character == '+') <= 1 &&
               (!normalized.Contains('+') || normalized.StartsWith('+'))
            ? normalized
            : null;
    }

    /// <summary>
    /// "anna.svensson@exempel.se" → "a***@exempel.se". Kunden ser vart koden
    /// gick utan att adressen exponeras för någon som råkat få svaret.
    /// </summary>
    public static string MaskEmail(string email)
    {
        var atIndex = email.IndexOf('@');
        if (atIndex <= 0)
        {
            return "***";
        }

        return $"{email[0]}***{email[atIndex..]}";
    }
}
