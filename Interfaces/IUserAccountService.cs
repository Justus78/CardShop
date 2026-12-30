using api.DTOs.Account;

namespace api.Interfaces
{
    // This interface is the CONTRACT the controller depends on.
    // The controller has no idea CartRepository-style DB access, UserManager,
    // or email sending exist — it only knows "I can call these methods and
    // get these results back." That's what lets you swap the implementation
    // later (e.g. add caching, change the email provider) without touching
    // the controller at all.
    public interface IUserAccountService
    {
        // ── New: business logic pulled out of the controller ──
        Task<AuthResult> LoginAsync(string username, string password);
        Task<RegisterResult> RegisterAsync(string username, string email, string password);
        Task<AuthStatusResult?> GetAuthStatusAsync(string email);

        // Exchanges the refresh cookie's token for a new access + refresh token.
        Task<AuthResult> RefreshAsync(string refreshToken);

        // Logout on this device (revokes this session's refresh tokens).
        Task LogoutAsync(string? refreshToken);

        // Logout everywhere: ends EVERY session of this user, on every device.
        Task LogoutEverywhereAsync(string userId);

        // ── Already existed, unchanged — shown here so the interface is complete ──
        // Sends a new verification email to this ADDRESS (not a user id, which an attacker
        // could enumerate). Returns nothing on purpose: the caller must not be able to tell
        // whether the address has an account, is already verified, or is on cooldown.
        Task ResendVerificationAsync(string email);
        Task<bool> VerifyEmailAsync(string userId, string token);
        Task<bool> SendPasswordResetLinkAsync(string email);
        Task<bool> ResetPasswordAsync(string email, string token, string newPassword);
    }
}