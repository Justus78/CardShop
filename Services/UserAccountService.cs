using api.DTOs.Account;
using api.Interfaces;
using CardShop.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Text;

namespace api.Services
{
    // LOGGING RULES USED IN THIS FILE
    //  - Never log passwords, JWTs, or email/reset tokens. Never log a whole request.
    //  - Identify people by user id wherever possible (usernames only when there is no
    //    user yet, e.g. a failed registration or a login for an unknown name).
    //  - Message templates with {Placeholders}, never string interpolation, so each
    //    value stays a searchable field in Application Insights.
    //  - Levels: Information = normal events, Warning = suspicious or failed security
    //    events, Error = something broke and needs a human.
    public class UserAccountService : IUserAccountService
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ITokenService _tokenService;
        private readonly IRefreshTokenService _refreshTokenService;
        private readonly IEmailService _emailService;
        private readonly IConfiguration _config;
        private readonly IMemoryCache _cache;
        private readonly ILogger<UserAccountService> _logger;

        // SignInManager was removed: LoginAsync now uses UserManager directly (see the
        // note there), so nothing in this class needs it any more.
        public UserAccountService(
            UserManager<ApplicationUser> userManager,
            ITokenService tokenService,
            IRefreshTokenService refreshTokenService,
            IEmailService emailService,
            IConfiguration config,
            IMemoryCache cache,
            ILogger<UserAccountService> logger)
        {
            _userManager = userManager;
            _tokenService = tokenService;
            _refreshTokenService = refreshTokenService;
            _emailService = emailService;
            _config = config;
            _cache = cache;
            _logger = logger;
        }

        public async Task<AuthResult> LoginAsync(string username, string password)
        {
            var user = await _userManager.Users.FirstOrDefaultAsync(x => x.UserName == username);
            if (user == null)
            {
                _logger.LogInformation("Login failed: no user named {Username}.", username);
                return AuthResult.Fail("Invalid Username or Password.");
            }

            const string lockedOutMessage = "Too many failed login attempts. Please try again in a few minutes.";

            // Why UserManager and not SignInManager.CheckPasswordSignInAsync: your Identity
            // option RequireConfirmedEmail = true makes that method refuse unverified users
            // BEFORE checking the password. Doing it here lets us check the password first.
            if (await _userManager.IsLockedOutAsync(user))
            {
                _logger.LogWarning("Login blocked: account {UserId} is locked out.", user.Id);
                return AuthResult.Fail(lockedOutMessage);
            }

            if (!await _userManager.CheckPasswordAsync(user, password))
            {
                await _userManager.AccessFailedAsync(user);

                if (await _userManager.IsLockedOutAsync(user))
                {
                    _logger.LogWarning("Account {UserId} was locked out after repeated failed logins.", user.Id);
                    return AuthResult.Fail(lockedOutMessage);
                }

                _logger.LogInformation("Login failed: wrong password for user {UserId}.", user.Id);
                return AuthResult.Fail("Invalid Username or Password.");
            }

            if (user.AccessFailedCount > 0)
            {
                await _userManager.ResetAccessFailedCountAsync(user);
            }

            if (!await _userManager.IsEmailConfirmedAsync(user))
            {
                _logger.LogInformation("Login refused: email not verified for user {UserId}.", user.Id);
                return AuthResult.Fail("Please verify your email before logging in.");
            }

            var token = await _tokenService.CreateToken(user);
            var refreshToken = await _refreshTokenService.IssueAsync(user);

            _logger.LogInformation("User {UserId} logged in.", user.Id);
            return AuthResult.Success(token, refreshToken, user.UserName!, user.Email!);
        }

        public Task<AuthResult> RefreshAsync(string refreshToken) =>
            _refreshTokenService.RotateAsync(refreshToken);

        // This device only: the refresh token's whole family is revoked, so the browser can
        // no longer get new access tokens. (An access token already issued stays valid for
        // its remaining few minutes; "log out everywhere" below kills it immediately too.)
        public async Task LogoutAsync(string? refreshToken)
        {
            if (!string.IsNullOrEmpty(refreshToken))
            {
                await _refreshTokenService.RevokeFamilyAsync(refreshToken);
            }
        }

        // Changing the SecurityStamp invalidates every ACCESS token issued before now (each
        // carries the stamp and the API compares it on every request), and every refresh
        // token is revoked, so nothing can renew a session. Password resets and role
        // changes change the stamp automatically inside Identity.
        public async Task LogoutEverywhereAsync(string userId)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null) return;

            await _userManager.UpdateSecurityStampAsync(user);
            await _refreshTokenService.RevokeAllForUserAsync(userId);
            _logger.LogInformation("All sessions revoked for user {UserId}.", userId);
        }

        public async Task<RegisterResult> RegisterAsync(string username, string email, string password)
        {
            // If this email address or username belongs to an account that was NEVER
            // verified (a typo'd address, an email that failed to send, someone who never
            // clicked the link), that account is removed so the name and address are free
            // again. A VERIFIED account is never touched. This is safe because the new
            // account must still prove it owns the email by clicking the link.
            await ReleaseUnverifiedAccountAsync(await _userManager.FindByEmailAsync(email));
            await ReleaseUnverifiedAccountAsync(await _userManager.FindByNameAsync(username));

            var appUser = new ApplicationUser
            {
                UserName = username,
                Email = email,
            };

            var createdUser = await _userManager.CreateAsync(appUser, password);
            if (!createdUser.Succeeded)
            {
                var errors = createdUser.Errors.Select(e => e.Description).ToList();
                _logger.LogWarning("Registration failed for {Username}: {Errors}", username, string.Join("; ", errors));
                return RegisterResult.Fail(errors);
            }

            var roleResult = await _userManager.AddToRoleAsync(appUser, "User");
            if (!roleResult.Succeeded)
            {
                var errors = roleResult.Errors.Select(e => e.Description).ToList();

                // Worth an Error: the account now EXISTS but has no role, so it needs a
                // human to fix. Common cause: the "User" role was never seeded in the
                // production database.
                _logger.LogError(
                    "User {UserId} was created but could not be given the 'User' role: {Errors}",
                    appUser.Id, string.Join("; ", errors));
                return RegisterResult.Fail(errors);
            }

            // The account exists from here on. A failing email provider must NOT turn this
            // into an error: before, the user got a 500, but their username and email were
            // already taken and they could never log in (unverified) or register again.
            // Now registration succeeds, the failure is logged, and the response tells the
            // frontend the email did not go out so it can offer "resend".
            var emailSent = true;
            try
            {
                await SendVerificationEmailAsync(appUser);
                _logger.LogInformation("User {UserId} registered; verification email sent.", appUser.Id);
            }
            catch (Exception)
            {
                // SendLoggedEmailAsync has already logged the details at Error level.
                emailSent = false;
                _logger.LogWarning(
                    "User {UserId} registered, but the verification email could not be sent. They can use resend-verification.",
                    appUser.Id);
            }

            return RegisterResult.Success(appUser.UserName!, appUser.Email!, emailSent);
        }

        // Deletes an account only if it has never verified its email and is not an admin.
        // An unverified account cannot log in, so it cannot have a cart, orders, or active
        // sessions. If the database refuses the delete anyway (for example an unexpected
        // order), it is left alone and the caller gets the normal "already taken" error.
        private async Task ReleaseUnverifiedAccountAsync(ApplicationUser? existing)
        {
            if (existing == null) return;
            if (await _userManager.IsEmailConfirmedAsync(existing)) return;
            if (await _userManager.IsInRoleAsync(existing, "Admin")) return;

            try
            {
                var result = await _userManager.DeleteAsync(existing);

                if (result.Succeeded)
                {
                    _logger.LogInformation(
                        "Removed unverified account {UserId} so its email or username could be registered again.",
                        existing.Id);
                }
                else
                {
                    _logger.LogWarning("Could not remove unverified account {UserId}: {Errors}",
                        existing.Id, string.Join("; ", result.Errors.Select(e => e.Description)));
                }
            }
            catch (DbUpdateException ex)
            {
                _logger.LogWarning(ex, "Could not remove unverified account {UserId}; leaving it in place.", existing.Id);
            }
        }

        public async Task<AuthStatusResult?> GetAuthStatusAsync(string email)
        {
            var user = await _userManager.FindByEmailAsync(email);
            if (user == null)
            {
                // A valid token whose user no longer exists: a deleted account, or a
                // signing key shared with another environment.
                _logger.LogWarning("Auth status requested with a token for an email that has no account.");
                return null;
            }

            var roles = await _userManager.GetRolesAsync(user);

            return new AuthStatusResult
            {
                Id = user.Id,
                UserName = user.UserName!,
                Email = user.Email!,
                Roles = roles
            };
        }

        // How long a user must wait between verification emails. Stops one person from
        // flooding someone's inbox even from many different IP addresses (the per-IP rate
        // limit alone can't prevent that). Held in memory, so it resets on app restart,
        // which is acceptable for this purpose.
        private static readonly TimeSpan ResendCooldown = TimeSpan.FromMinutes(1);

        public async Task ResendVerificationAsync(string email)
        {
            var user = await _userManager.FindByEmailAsync(email);

            // Every early return is silent on purpose, so the response can't be used to
            // discover which email addresses have accounts.
            if (user == null)
            {
                _logger.LogInformation("Verification resend requested for an email address with no account.");
                return;
            }

            if (await _userManager.IsEmailConfirmedAsync(user))
            {
                _logger.LogInformation("Verification resend requested for already verified user {UserId}.", user.Id);
                return;
            }

            var cooldownKey = $"resend-verification:{user.Id}";
            if (_cache.TryGetValue(cooldownKey, out _))
            {
                _logger.LogInformation("Verification resend for user {UserId} skipped: cooldown active.", user.Id);
                return;
            }

            _cache.Set(cooldownKey, true, ResendCooldown);

            try
            {
                await SendVerificationEmailAsync(user);
                _logger.LogInformation("Verification email re-sent to user {UserId}.", user.Id);
            }
            catch (Exception)
            {
                // Already logged by SendLoggedEmailAsync. Free the cooldown so the user can
                // retry once the email problem is fixed, and don't reveal the failure.
                _cache.Remove(cooldownKey);
            }
        }

        // The ONE place the verification email is built, used by registration and resend.
        // Throws if the email provider fails; callers decide what that means.
        private async Task SendVerificationEmailAsync(ApplicationUser user)
        {
            var token = await _userManager.GenerateEmailConfirmationTokenAsync(user);
            var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

            var frontendBaseUrl = _config["Frontend:BaseUrl"] ?? "http://localhost:5173";
            var confirmationLink = $"{frontendBaseUrl}/verify-email?userId={user.Id}&token={encodedToken}";

            await SendLoggedEmailAsync(
                user.Id,
                "verification",
                user.Email!,
                "Verify your email - The Bearded Troll",
                $@"
                <h2>Welcome to The Bearded Troll!</h2>
                <p>Please click below to verify your email address.</p>
                <a href='{confirmationLink}'
                   style='display:inline-block;padding:10px 20px;background-color:#4f46e5;color:#fff;text-decoration:none;border-radius:6px;'>
                   Verify Email
                </a>");
        }

        public async Task<bool> VerifyEmailAsync(string userId, string token)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
            {
                _logger.LogWarning("Email verification attempted for unknown user id {UserId}.", userId);
                return false;
            }

            var decodedToken = TryDecodeToken(token);
            if (decodedToken == null)
            {
                _logger.LogWarning("Email verification for user {UserId} failed: malformed token.", userId);
                return false;
            }

            var result = await _userManager.ConfirmEmailAsync(user, decodedToken);
            if (!result.Succeeded)
            {
                _logger.LogWarning("Email verification failed for user {UserId}: {Errors}",
                    userId, string.Join("; ", result.Errors.Select(e => e.Description)));
                return false;
            }

            _logger.LogInformation("User {UserId} verified their email.", userId);
            return true;
        }

        public async Task<bool> SendPasswordResetLinkAsync(string email)
        {
            var user = await _userManager.FindByEmailAsync(email);
            if (user == null)
            {
                // The email address itself is not logged (it is personal data).
                _logger.LogInformation("Password reset requested for an email address with no account.");
                return false;
            }

            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var encodedToken = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

            var frontendUrl = _config["Frontend:BaseUrl"] ?? "http://localhost:5173";
            var resetLink = $"{frontendUrl}/reset-password?email={Uri.EscapeDataString(user.Email!)}&token={encodedToken}";

            await SendLoggedEmailAsync(
                user.Id,
                "password reset",
                user.Email!,
                "Reset your password - The Bearded Troll",
                $"<p>Click below to reset your password:</p><a href='{resetLink}'>Reset Password</a>");

            _logger.LogInformation("Password reset email sent to user {UserId}.", user.Id);
            return true;
        }

        public async Task<bool> ResetPasswordAsync(string email, string token, string newPassword)
        {
            var user = await _userManager.FindByEmailAsync(email);
            if (user == null)
            {
                _logger.LogWarning("Password reset attempted for an email address with no account.");
                return false;
            }

            var decodedToken = TryDecodeToken(token);
            if (decodedToken == null)
            {
                _logger.LogWarning("Password reset for user {UserId} failed: malformed token.", user.Id);
                return false;
            }

            var result = await _userManager.ResetPasswordAsync(user, decodedToken, newPassword);
            if (!result.Succeeded)
            {
                _logger.LogWarning("Password reset failed for user {UserId}: {Errors}",
                    user.Id, string.Join("; ", result.Errors.Select(e => e.Description)));
                return false;
            }

            _logger.LogInformation("Password was reset for user {UserId}.", user.Id);
            return true;
        }

        // Sends an email, and if the email provider fails, records WHICH kind of email
        // and for WHICH user before rethrowing (so behavior is unchanged: the caller
        // still gets the exception). A silent email failure is one of the most common
        // problems right after deploying, because production has different email
        // settings from your machine.
        private async Task SendLoggedEmailAsync(string userId, string purpose, string to, string subject, string htmlBody)
        {
            try
            {
                await _emailService.SendEmailAsync(to, subject, htmlBody);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send {Purpose} email to user {UserId}.", purpose, userId);
                throw;
            }
        }

        // The tokens in emailed links come from the browser, so they can be truncated or
        // tampered with. Base64UrlDecode throws FormatException on bad input, which
        // used to surface as a 500. Now a bad token is just a failed verification/reset.
        private static string? TryDecodeToken(string token)
        {
            try
            {
                return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token));
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}