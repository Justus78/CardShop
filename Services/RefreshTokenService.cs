using api.Auth;
using api.DTOs.Account;
using api.Interfaces;
using api.Models;
using CardShop.Data;
using CardShop.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

namespace api.Services
{
    public class RefreshTokenService : IRefreshTokenService
    {
        // Two tabs can refresh at the same moment with the same cookie; the loser must not
        // be treated as a thief. A reuse of an already-spent token within this window is
        // simply refused. After it, reuse is treated as theft and the family is revoked.
        private static readonly TimeSpan ReuseGracePeriod = TimeSpan.FromSeconds(10);

        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ITokenService _tokenService;
        private readonly IConfiguration _config;
        private readonly ILogger<RefreshTokenService> _logger;

        public RefreshTokenService(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            ITokenService tokenService,
            IConfiguration config,
            ILogger<RefreshTokenService> logger)
        {
            _context = context;
            _userManager = userManager;
            _tokenService = tokenService;
            _config = config;
            _logger = logger;
        }

        public async Task<string> IssueAsync(ApplicationUser user)
        {
            var now = DateTime.UtcNow;

            // Housekeeping: drop this user's expired rows. Rows of live sessions are kept
            // (spent tokens are needed to detect replays) until they expire.
            await _context.RefreshTokens
                .Where(r => r.UserId == user.Id && r.ExpiresAt < now)
                .ExecuteDeleteAsync();

            return await CreateRowAsync(user, familyId: Guid.NewGuid(), familyStartedAt: now);
        }

        public async Task<AuthResult> RotateAsync(string rawRefreshToken)
        {
            var failed = AuthResult.Fail("Session expired. Please log in again.");
            var now = DateTime.UtcNow;
            var hash = HashToken(rawRefreshToken);

            var stored = await _context.RefreshTokens
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.TokenHash == hash);

            if (stored == null || stored.RevokedAt != null || stored.ExpiresAt <= now)
            {
                return failed;
            }

            if (stored.UsedAt != null)
            {
                // A spent token is being presented again.
                if (now - stored.UsedAt.Value > ReuseGracePeriod)
                {
                    _logger.LogWarning(
                        "A spent refresh token was reused for user {UserId} (family {FamilyId}). Possible token theft: revoking the whole session.",
                        stored.UserId, stored.FamilyId);
                    await RevokeFamilyByIdAsync(stored.FamilyId);
                }
                return failed;
            }

            var user = await _userManager.FindByIdAsync(stored.UserId);
            if (user == null ||
                user.SecurityStamp != stored.SecurityStamp ||
                !await _userManager.IsEmailConfirmedAsync(user) ||
                await _userManager.IsLockedOutAsync(user))
            {
                // Password was reset, user logged out everywhere, account locked, deleted...
                await RevokeFamilyByIdAsync(stored.FamilyId);
                return failed;
            }

            // Spend the token with ONE conditional UPDATE, so two simultaneous requests
            // can't both succeed with the same token: only one gets "1 row affected".
            var claimed = await _context.RefreshTokens
                .Where(r => r.Id == stored.Id && r.UsedAt == null && r.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.UsedAt, now));

            if (claimed != 1) return failed;

            var newRefresh = await CreateRowAsync(user, stored.FamilyId, stored.FamilyStartedAt);
            var access = await _tokenService.CreateToken(user);

            return AuthResult.Success(access, newRefresh, user.UserName!, user.Email!);
        }

        public async Task RevokeFamilyAsync(string rawRefreshToken)
        {
            var hash = HashToken(rawRefreshToken);

            var familyId = await _context.RefreshTokens
                .AsNoTracking()
                .Where(r => r.TokenHash == hash)
                .Select(r => (Guid?)r.FamilyId)
                .FirstOrDefaultAsync();

            if (familyId != null)
            {
                await RevokeFamilyByIdAsync(familyId.Value);
            }
        }

        public async Task RevokeAllForUserAsync(string userId)
        {
            await _context.RefreshTokens
                .Where(r => r.UserId == userId && r.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTime.UtcNow));
        }

        // ── helpers ──

        private async Task RevokeFamilyByIdAsync(Guid familyId)
        {
            await _context.RefreshTokens
                .Where(r => r.FamilyId == familyId && r.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTime.UtcNow));
        }

        private async Task<string> CreateRowAsync(ApplicationUser user, Guid familyId, DateTime familyStartedAt)
        {
            var now = DateTime.UtcNow;

            // 64 random bytes from the operating system's secure generator.
            var raw = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(64));

            // Idle limit, but never beyond the absolute cap for this session.
            var expiresAt = now + AuthSession.GetRefreshIdleLifetime(_config);
            var cap = familyStartedAt + AuthSession.GetMaxSession(_config);
            if (expiresAt > cap) expiresAt = cap;

            _context.RefreshTokens.Add(new RefreshToken
            {
                UserId = user.Id,
                TokenHash = HashToken(raw),
                FamilyId = familyId,
                SecurityStamp = user.SecurityStamp ?? string.Empty,
                CreatedAt = now,
                ExpiresAt = expiresAt,
                FamilyStartedAt = familyStartedAt
            });

            await _context.SaveChangesAsync();
            return raw;
        }

        // The token is already 512 bits of randomness, so a plain SHA-256 is enough
        // (slow password hashing is only needed for low-entropy secrets like passwords).
        private static string HashToken(string raw) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}
