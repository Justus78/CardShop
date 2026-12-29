using api.DTOs.Account;
using CardShop.Models;

namespace api.Interfaces
{
    public interface IRefreshTokenService
    {
        // Login: starts a new device session and returns the raw refresh token to put in
        // the cookie. Only its hash is stored.
        Task<string> IssueAsync(ApplicationUser user);

        // Exchanges a refresh token for a NEW access token + NEW refresh token. The old
        // refresh token is spent. Fails (Succeeded = false) for unknown, expired, used,
        // revoked or stamp-mismatched tokens.
        Task<AuthResult> RotateAsync(string rawRefreshToken);

        // Logout on THIS device: revokes the whole family of the given token.
        Task RevokeFamilyAsync(string rawRefreshToken);

        // Logout everywhere: revokes every refresh token the user has.
        Task RevokeAllForUserAsync(string userId);
    }
}
