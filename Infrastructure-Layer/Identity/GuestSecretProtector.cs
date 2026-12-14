using System.Security.Cryptography;
using System.Text;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Microsoft.Extensions.Configuration;

namespace Infrastructure_Layer.Identity;

/// <summary>
/// ADR 0022. Samma princip som refresh-tokens: klartexten lämnar servern bara
/// i det utskickade mejlet, databasen håller enbart en nyckelad hash. Peppern
/// är obligatorisk — utan den skulle en läckt databas göra koder gissningsbara.
/// </summary>
public sealed class GuestSecretProtector : IGuestSecretProtector
{
    private const string PepperKey = "GuestBooking:SecretPepper";

    private readonly byte[] _pepper;

    public GuestSecretProtector(IConfiguration configuration)
    {
        var pepper = configuration[PepperKey];
        if (string.IsNullOrWhiteSpace(pepper))
        {
            throw new InvalidOperationException($"{PepperKey} must be configured.");
        }

        _pepper = Encoding.UTF8.GetBytes(pepper);
    }

    public string CreateVerificationCode()
    {
        var exclusiveUpperBound = (int)Math.Pow(10, GuestBookingPolicy.VerificationCodeDigits);
        var value = RandomNumberGenerator.GetInt32(0, exclusiveUpperBound);
        return value.ToString(new string('0', GuestBookingPolicy.VerificationCodeDigits));
    }

    public string CreateManagementToken()
    {
        // 256 bitar; URL-säkert så att länken överlever mejlklienter utan escaping.
        var randomBytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncode(randomBytes);
    }

    public string Hash(string secret)
    {
        using var hmac = new HMACSHA256(_pepper);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(secret));
        return Convert.ToBase64String(hash);
    }

    public bool Matches(string secret, string expectedHash)
    {
        var actual = Encoding.UTF8.GetBytes(Hash(secret));
        var expected = Encoding.UTF8.GetBytes(expectedHash ?? string.Empty);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static string Base64UrlEncode(byte[] value) =>
        Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
