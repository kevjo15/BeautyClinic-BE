using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Repositories.RefreshToken
{
    public class RefreshTokenRepository : IRefreshTokenRepository
    {
        private readonly ElsaBeautyDbContext _context;

        public RefreshTokenRepository(ElsaBeautyDbContext context)
        {
            _context = context;
        }

        public async Task<UserRefreshToken> CreateAsync(UserRefreshToken refreshToken)
        {
            await _context.UserRefreshTokens.AddAsync(refreshToken);
            await _context.SaveChangesAsync();
            return refreshToken;
        }

        public async Task<UserRefreshToken?> GetByTokenHashAsync(string tokenHash)
        {
            return await _context.UserRefreshTokens
                .FirstOrDefaultAsync(rt => rt.TokenHash == tokenHash);
        }

        public async Task<List<UserRefreshToken>> GetActiveTokensByUserIdAsync(string userId)
        {
            return await _context.UserRefreshTokens
                .Where(rt => rt.UserId == userId && rt.RevokedAt == null && rt.ExpiresAt > DateTime.UtcNow)
                .ToListAsync();
        }

        public async Task<List<UserRefreshToken>> GetAllTokensByUserIdAsync(string userId)
        {
            return await _context.UserRefreshTokens
                .Where(rt => rt.UserId == userId)
                .OrderByDescending(rt => rt.CreatedAt)
                .ToListAsync();
        }

        public async Task UpdateAsync(UserRefreshToken refreshToken)
        {
            _context.UserRefreshTokens.Update(refreshToken);
            await _context.SaveChangesAsync();
        }

        public async Task<bool> TryRotateAsync(string oldHash, UserRefreshToken successor, string? ipAddress)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            var now = DateTime.UtcNow;
            var consumed = await _context.UserRefreshTokens
                .Where(token => token.TokenHash == oldHash && token.UserId == successor.UserId &&
                    token.RevokedAt == null && token.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(token => token.RevokedAt, now)
                    .SetProperty(token => token.RevokedByIp, ipAddress)
                    .SetProperty(token => token.ReplacedByTokenHash, successor.TokenHash)
                    .SetProperty(token => token.RevokedReason, "Rotated - replaced by new token"));
            if (consumed != 1) return false;
            _context.UserRefreshTokens.Add(successor);
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        }

        public Task RevokeAllTokensForUserAsync(string userId, string? revokedByIp = null, string? reason = null) =>
            RevokeSessionsAsync(userId, revokedByIp, reason ?? "User logout - all tokens revoked", includeExpired: false);

        public async Task RevokeTokenChainAsync(string tokenHash, string? revokedByIp = null, string? reason = null)
        {
            var token = await GetByTokenHashAsync(tokenHash);
            if (token == null) return;

            await RevokeSessionsAsync(token.UserId, revokedByIp,
                reason ?? "Token reuse detected - chain invalidated", includeExpired: true);
        }

        private async Task RevokeSessionsAsync(string userId, string? ipAddress, string reason, bool includeExpired)
        {
            // Keep the user's token range locked through this update, even inside
            // the account-deletion transaction. A concurrent rotation must either
            // see the revocation or have its successor included in the update.
            var now = DateTime.UtcNow;
            await _context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE [UserRefreshTokens] WITH (HOLDLOCK)
                SET [RevokedAt] = {now}, [RevokedByIp] = {ipAddress}, [RevokedReason] = {reason}
                WHERE [UserId] = {userId} AND [RevokedAt] IS NULL
                    AND ({includeExpired} = 1 OR [ExpiresAt] > {now})
                """);
        }

        public async Task DeleteExpiredTokensAsync(DateTime olderThan)
        {
            var expiredTokens = await _context.UserRefreshTokens
                .Where(rt => rt.ExpiresAt < olderThan || (rt.RevokedAt != null && rt.RevokedAt < olderThan))
                .ToListAsync();

            _context.UserRefreshTokens.RemoveRange(expiredTokens);
            await _context.SaveChangesAsync();
        }
    }
}
