using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Database;

/// <summary>Never treat a legacy migration history as a fresh clinic database.</summary>
public static class DatabaseMigrationSafety
{
    public static async Task EnsureKnownHistoryAsync(ElsaBeautyDbContext database, CancellationToken cancellationToken = default)
    {
        var known = database.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = await database.Database.GetAppliedMigrationsAsync(cancellationToken);
        if (applied.Any(migration => !known.Contains(migration)))
            throw new InvalidOperationException("Database migration history requires an approved baseline transition. Automatic migration has been stopped; no baseline conversion is performed by startup.");
    }
}
