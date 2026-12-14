using Domain_Layer.Models.SaaS;

namespace Application_Layer.Interfaces;

public interface ICustomerRecordRepository
{
    Task<List<CustomerRecordModel>> SearchAsync(string query, int limit);
    Task<CustomerRecordModel?> GetByIdAsync(Guid id);
    Task AddAsync(CustomerRecordModel customer);

    /// <summary>
    /// ADR 0022: exakt matchning på normaliserad e-post inom aktuell organisation.
    /// Anroparen får bara återanvända posten när träffen är entydig — vid flera
    /// träffar skapas en ny post i stället för att gissa mellan dubbletter.
    /// </summary>
    Task<List<CustomerRecordModel>> FindActiveByNormalizedEmailAsync(string normalizedEmail, int limit);

    /// <summary>Stagar en ny post på den delade contexten; anroparen sparar i sin transaktion.</summary>
    void Stage(CustomerRecordModel customer);

    /// <summary>Kundposten som redan är kopplad till kontot i aktuell organisation, om någon.</summary>
    Task<CustomerRecordModel?> GetLinkedRecordAsync(string userId);

    /// <summary>
    /// ADR 0022: kandidater för kontolänkning — aktiva, ännu okopplade poster med
    /// exakt denna normaliserade e-post inom aktuell organisation. Anroparen länkar
    /// bara vid en entydig träff; flera träffar får aldrig slås ihop automatiskt.
    /// </summary>
    Task<List<CustomerRecordModel>> FindLinkableByNormalizedEmailAsync(string normalizedEmail, int limit);

    /// <summary>
    /// Kopplar posten till kontot. Returnerar false när posten hunnit kopplas av
    /// någon annan, så en samtidig begäran inte tyst tar över en annan persons post.
    /// </summary>
    Task<bool> TryLinkToUserAsync(Guid customerRecordId, string userId);
}
