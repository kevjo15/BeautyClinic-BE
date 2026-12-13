using Application_Layer.Common;

namespace Application_Layer.Interfaces;

public interface IBusinessScopeResolver
{
    Task<ResolvedBusinessScope?> ResolveDefaultAsync(
        string? userId,
        CancellationToken cancellationToken = default);

    Task<ResolvedBusinessScope?> ResolveLocationAsync(
        string userId,
        Guid locationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Filialen en besökare valt, utpekad med sin publika adress. Kräver inget
    /// medlemskap — vem som helst får boka — men platsen måste tillhöra den här
    /// driftsättningens klinik och vara publicerad. Sluggen är alltså en
    /// förfrågan, inte ett beslut: klienten kan aldrig peka ut en plats servern
    /// inte redan gjort bokningsbar.
    /// </summary>
    Task<ResolvedBusinessScope?> ResolvePublicLocationAsync(
        string locationSlug,
        string? userId,
        CancellationToken cancellationToken = default);
}
