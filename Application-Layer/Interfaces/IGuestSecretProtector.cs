namespace Application_Layer.Interfaces;

/// <summary>
/// ADR 0022: engångskoder och hanteringstokens lagras bara som nyckelad hash,
/// på samma sätt som refresh-tokens. Klartexten finns enbart i det utskickade
/// mejlet och får aldrig loggas, auditeras eller returneras i ett API-svar.
/// </summary>
public interface IGuestSecretProtector
{
    /// <summary>Sexsiffrig engångskod från kryptografiskt slumptal.</summary>
    string CreateVerificationCode();

    /// <summary>Högentropitoken (256 bitar) i URL-säker form.</summary>
    string CreateManagementToken();

    string Hash(string secret);

    /// <summary>Tidskonstant jämförelse så att svarstiden inte läcker koden.</summary>
    bool Matches(string secret, string expectedHash);
}
