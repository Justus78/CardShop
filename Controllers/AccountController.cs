using api.Auth;
using api.DTOs.Account;
using api.Extensions;
using api.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace api.Controllers
{
    [Route("api/account")]
    public class AccountController : ControllerBase
    {
        private readonly IUserAccountService _userAccountService;
        private readonly IWebHostEnvironment _env;
        private readonly IConfiguration _config;

        public AccountController(IUserAccountService userAccountService, IWebHostEnvironment env, IConfiguration config)
        {
            _userAccountService = userAccountService;
            _env = env;
            _config = config;
        }

        // Cookie flags (HttpOnly, Secure, SameSite from Auth:CookieSameSite, Path) are defined
        // in one place: AuthSession.BuildCookieOptions.
        // Both cookies are set together, here, so login and refresh can't drift apart.
        private void SetAuthCookies(string accessToken, string refreshToken)
        {
            var now = DateTimeOffset.UtcNow;

            Response.Cookies.Append(AuthSession.AccessCookieName, accessToken,
                AuthSession.BuildCookieOptions(_config, now.Add(AuthSession.GetAccessTokenLifetime(_config))));

            // Path-restricted: the browser only sends this cookie to /api/account/*.
            Response.Cookies.Append(AuthSession.RefreshCookieName, refreshToken,
                AuthSession.BuildCookieOptions(_config, now.Add(AuthSession.GetRefreshIdleLifetime(_config)),
                    AuthSession.RefreshCookiePath));
        }

        // Deleting needs the same Path/flags that were used to set the cookie.
        private void ClearAuthCookies()
        {
            Response.Cookies.Delete(AuthSession.AccessCookieName, AuthSession.BuildCookieOptions(_config));
            Response.Cookies.Delete(AuthSession.RefreshCookieName,
                AuthSession.BuildCookieOptions(_config, path: AuthSession.RefreshCookiePath));
        }

        [EnableRateLimiting(RateLimitingExtensions.AuthAttemptsPolicy)]
        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginDto loginDto)
        {
            if (!ModelState.IsValid) { return BadRequest(ModelState); }

            var result = await _userAccountService.LoginAsync(loginDto.Username, loginDto.Password);

            if (!result.Succeeded)
            {
                return Unauthorized(new LoginErrorDto { Error = result.ErrorMessage! });
            }

            SetAuthCookies(result.Token!, result.RefreshToken!);

            // The token is in the response body ONLY in Development, so it can be pasted
            // into Swagger's Authorize button. In production it travels only in the
            // HttpOnly cookie, which page scripts cannot read.
            return Ok(new
            {
                token = _env.IsDevelopment() ? result.Token : null,
                UserName = result.UserName,
                Email = result.Email
            });
        }

        [EnableRateLimiting(RateLimitingExtensions.EmailSendingPolicy)]
        [HttpPost("register")]
        public async Task<IActionResult> Register([FromBody] RegisterDto registerDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var result = await _userAccountService.RegisterAsync(
                registerDto.Username, registerDto.EmailAddress, registerDto.Password);

            if (!result.Succeeded)
            {
                // A taken username or email, or a password that breaks the rules, is the
                // user's input being rejected, so it is a 400. It used to be a 500, which
                // is also logged as a server failure.
                return BadRequest(result.Errors);
            }

            // The account exists either way. EmailSent tells the frontend whether to say
            // "check your email" or to show a "resend verification email" button.
            return Ok(new
            {
                Message = result.EmailSent
                    ? "Registration successful! Please check your email to verify your account."
                    : "Your account was created, but we couldn't send the verification email. Please use \"resend verification email\" in a few minutes.",
                result.EmailSent,
                result.UserName,
                result.Email
            });
        }

        // Called by the frontend when an API request returns 401 (the access token has
        // expired, which happens every 15 minutes). It reads the refresh cookie, and on
        // success sets a NEW access cookie and a NEW refresh cookie. The frontend then
        // repeats the request that failed. Not [Authorize]: the access token is the very
        // thing that has expired.
        [EnableRateLimiting(RateLimitingExtensions.RefreshPolicy)]
        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh()
        {
            var refreshToken = Request.Cookies[AuthSession.RefreshCookieName];

            if (string.IsNullOrEmpty(refreshToken))
            {
                return Unauthorized(new LoginErrorDto { Error = "Not logged in." });
            }

            var result = await _userAccountService.RefreshAsync(refreshToken);

            if (!result.Succeeded)
            {
                ClearAuthCookies(); // the session is dead; stop the browser sending it
                return Unauthorized(new LoginErrorDto { Error = result.ErrorMessage! });
            }

            SetAuthCookies(result.Token!, result.RefreshToken!);

            return Ok(new
            {
                token = _env.IsDevelopment() ? result.Token : null,
                UserName = result.UserName,
                Email = result.Email
            });
        }

        // Logout on THIS device. Safe to call when already logged out.
        [HttpPost("logout")]
        public async Task<IActionResult> Logout()
        {
            await _userAccountService.LogoutAsync(Request.Cookies[AuthSession.RefreshCookieName]);
            ClearAuthCookies();
            return Ok(new { message = "Logged out" });
        }

        // Logout on EVERY device, and immediately invalidates access tokens too. Use for
        // "I think my account was compromised" and after a password change.
        [Authorize]
        [HttpPost("logout-all")]
        public async Task<IActionResult> LogoutAll()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (userId != null)
            {
                await _userAccountService.LogoutEverywhereAsync(userId);
            }

            ClearAuthCookies();
            return Ok(new { message = "Logged out on all devices" });
        }

        [Authorize]
        [HttpGet("status")]
        public async Task<IActionResult> GetAuthStatus()
        {
            var userEmail = User.FindFirstValue(ClaimTypes.Email);
            var status = await _userAccountService.GetAuthStatusAsync(userEmail!);

            if (status == null) return Unauthorized();

            return Ok(status);
        }

        // Replaces send-verification/{userId}, which took a user id (guessable, and anyone
        // could trigger emails to anyone). This takes the email address and ALWAYS answers
        // the same way, whether or not the address has an account, is already verified, or
        // was emailed a moment ago, so it can't be used to find out who is registered.
        [EnableRateLimiting(RateLimitingExtensions.EmailSendingPolicy)]
        [HttpPost("resend-verification")]
        public async Task<IActionResult> ResendVerification([FromBody] ResendVerificationDto dto)
        {
            await _userAccountService.ResendVerificationAsync(dto.Email);

            return Ok(new
            {
                message = "If that address has an account that isn't verified yet, a new verification email is on its way."
            });
        }

        [EnableRateLimiting(RateLimitingExtensions.AuthAttemptsPolicy)]
        [HttpPost("verify-email")]
        public async Task<IActionResult> VerifyEmail([FromBody] EmailVerificationDto dto)
        {
            var success = await _userAccountService.VerifyEmailAsync(dto.UserId, dto.Token);
            if (!success)
                return BadRequest(new { message = "Email verification failed." });

            return Ok(new { message = "Email verified successfully." });
        }

        [EnableRateLimiting(RateLimitingExtensions.EmailSendingPolicy)]
        [HttpPost("forgot-password")]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto dto)
        {
            // The result is deliberately ignored. Answering "that email doesn't exist"
            // (400) versus "email sent" (200) would let anyone check which email
            // addresses have accounts here. Every request now gets the same answer.
            await _userAccountService.SendPasswordResetLinkAsync(dto.Email);

            return Ok(new { message = "If an account exists for that email, a password reset link has been sent." });
        }

        [EnableRateLimiting(RateLimitingExtensions.AuthAttemptsPolicy)]
        [HttpPost("reset-password")]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto dto)
        {
            var success = await _userAccountService.ResetPasswordAsync(dto.Email, dto.Token, dto.NewPassword);
            if (!success)
                return BadRequest(new { message = "Password reset failed." });

            return Ok(new { message = "Password reset successfully." });
        }
    }
}