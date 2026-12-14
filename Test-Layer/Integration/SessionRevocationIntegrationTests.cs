using Application_Layer.Interfaces;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Test_Layer.Integration;

public sealed partial class ConversationTransportIntegrationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task Account_wide_revocation_covers_a_concurrent_refresh(bool reuseDetected)
    {
        var user = _customerId.ToString();
        var current = NewRefresh(user, Guid.NewGuid().ToString("N"));
        var successor = NewRefresh(user, Guid.NewGuid().ToString("N"));
        var other = NewRefresh(_employeeId, Guid.NewGuid().ToString("N"));
        using (var setup = _factory!.Services.CreateScope())
        {
            var database = setup.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
            database.UserRefreshTokens.AddRange(current, other);
            await database.SaveChangesAsync();
        }

        using var logout = _factory.Services.CreateScope();
        using var refresh = _factory.Services.CreateScope();
        var db = logout.ServiceProvider.GetRequiredService<ElsaBeautyDbContext>();
        var tokens = logout.ServiceProvider.GetRequiredService<IRefreshTokenRepository>();
        var rotation = refresh.ServiceProvider.GetRequiredService<IRefreshTokenRepository>();
        // Force rotation into the gap if revocation reads a list and saves it later.
        // With a single SQL update there is no gap, so try rotation immediately afterwards.
        bool? rotated = null;
        db.SavingChanges += (_, _) =>
            rotated ??= rotation.TryRotateAsync(current.TokenHash, successor, null).GetAwaiter().GetResult();

        if (reuseDetected)
            await tokens.RevokeTokenChainAsync(current.TokenHash);
        else
            await tokens.RevokeAllTokensForUserAsync(user);
        rotated ??= await rotation.TryRotateAsync(current.TokenHash, successor, null);

        var active = db.UserRefreshTokens.AsNoTracking().Where(t => t.RevokedAt == null);
        Assert.That(await active.AnyAsync(t => t.Id == other.Id), Is.True);
        Assert.That(await active.AnyAsync(t => t.UserId == user), Is.False,
            $"A refresh session survived account-wide revocation (rotation succeeded: {rotated}).");
    }
}
