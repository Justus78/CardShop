namespace api.Auth
{
    // Everything about the login session that more than one file needs to agree on:
    // cookie names and flags, the custom claim, and the lifetimes.
    //
    // THE MODEL (two tokens):
    //   access token  - a short-lived JWT (default 15 min) in the "access_token" cookie.
    //                   Sent with every API request. Checked against the user's SecurityStamp.
    //   refresh token - a long random string (default idle 7 days, hard cap 30 days) in the
    //                   "refresh_token" cookie. It is ONLY sent to /api/account/* and its only
    //                   job is to get a new access token. It is single-use: every refresh
    //                   returns a NEW refresh token, and the old one stops working.
    public static class AuthSession
    {
        public const string AccessCookieName = "access_token";
        public const string RefreshCookieName = "refresh_token";

        // The refresh cookie is only sent by the browser to URLs under this path, so it is
        // not attached to every product/cart/order request.
        public const string RefreshCookiePath = "/api/account";

        // Custom claim inside the access token: the user's SecurityStamp when it was issued.
        // Identity changes the stamp on password change/reset, role change and "log out
        // everywhere", so a token with an older stamp is dead.
        public const string SecurityStampClaim = "sstamp";

        // Config: JWT:AccessTokenMinutes (default 15, limited to 5..60).
        public static TimeSpan GetAccessTokenLifetime(IConfiguration config) =>
            TimeSpan.FromMinutes(Math.Clamp(config.GetValue("JWT:AccessTokenMinutes", 15), 5, 60));

        // How long a user can be away (IDLE) and still be silently logged back in.
        // Each refresh restarts this clock. Config: JWT:RefreshTokenDays (default 7, 1..30).
        public static TimeSpan GetRefreshIdleLifetime(IConfiguration config) =>
            TimeSpan.FromDays(Math.Clamp(config.GetValue("JWT:RefreshTokenDays", 7), 1, 30));

        // Absolute limit since the password was typed. After this the user logs in again
        // even if they were active the whole time. Config: JWT:MaxSessionDays (default 30, 1..90).
        public static TimeSpan GetMaxSession(IConfiguration config) =>
            TimeSpan.FromDays(Math.Clamp(config.GetValue("JWT:MaxSessionDays", 30), 1, 90));

        // One definition of the cookie flags. Setting and deleting a cookie must use the
        // SAME flags and Path, or the browser keeps the old one.
        // SameSite comes from Auth:CookieSameSite: "None" for local development (frontend
        // on localhost:5173 is a different site than the API), "Lax" in production.
        // Missing or unrecognized values fall back to Lax, the safer choice.
        public static CookieOptions BuildCookieOptions(IConfiguration config, DateTimeOffset? expires = null, string path = "/")
        {
            var sameSite = Enum.TryParse<SameSiteMode>(config["Auth:CookieSameSite"], ignoreCase: true, out var parsed)
                ? parsed
                : SameSiteMode.Lax;

            return new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = sameSite,
                Path = path,
                Expires = expires
            };
        }
    }
}
