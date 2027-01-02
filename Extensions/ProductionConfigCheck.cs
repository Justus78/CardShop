namespace api.Extensions
{
    // Refuses to start a NON-development app with missing or unsafe configuration.
    //
    // Why: without this, a forgotten setting in Azure shows up later as a confusing failure
    // in the middle of someone's checkout (a null Stripe key, emails that silently never
    // send). Failing at startup instead gives one clear message, in the log stream, before
    // any customer touches the app.
    //
    // It checks that settings EXIST and look right. It never writes a setting's VALUE
    // anywhere, so secrets can't end up in logs.
    public static class ProductionConfigCheck
    {
        public static void Validate(IConfiguration config, IHostEnvironment env, ILogger logger)
        {
            if (env.IsDevelopment()) return;

            var problems = new List<string>();

            void Require(string key)
            {
                if (string.IsNullOrWhiteSpace(config[key])) problems.Add($"{key} is missing.");
            }

            // ── Required settings ──
            if (string.IsNullOrWhiteSpace(config.GetConnectionString("DefaultConnection")))
                problems.Add("ConnectionStrings:DefaultConnection is missing.");

            Require("JWT:Issuer");
            Require("JWT:Audience");

            var signingKey = config["JWT:SigningKey"];
            if (string.IsNullOrWhiteSpace(signingKey))
                problems.Add("JWT:SigningKey is missing.");
            else if (signingKey.Length < 64)
                problems.Add("JWT:SigningKey is too short (use at least 64 characters; a 64-byte random value as Base64 is 88).");

            var stripeKey = config["Stripe:SecretKey"];
            if (string.IsNullOrWhiteSpace(stripeKey))
                problems.Add("Stripe:SecretKey is missing.");
            else if (!stripeKey.StartsWith("sk_"))
                problems.Add("Stripe:SecretKey does not look like a Stripe secret key (it should start with sk_).");

            var webhookSecret = config["Stripe:WebhookSecret"];
            if (string.IsNullOrWhiteSpace(webhookSecret))
                problems.Add("Stripe:WebhookSecret is missing.");
            else if (!webhookSecret.StartsWith("whsec_"))
                problems.Add("Stripe:WebhookSecret does not look like a webhook signing secret (it should start with whsec_).");

            Require("Zoho:FromEmail");
            Require("Zoho:AppPassword");

            // The exact property names live in CloudinarySettings; checking that the section
            // has several non-empty values avoids hard-coding them here.
            var cloudinaryValues = config.GetSection("CloudinarySettings").GetChildren()
                .Count(c => !string.IsNullOrWhiteSpace(c.Value));
            if (cloudinaryValues < 3)
                problems.Add("CloudinarySettings is incomplete (cloud name, API key and API secret are needed).");

            var frontendUrl = config["Frontend:BaseUrl"];
            if (string.IsNullOrWhiteSpace(frontendUrl))
                problems.Add("Frontend:BaseUrl is missing (verification and reset emails link to it).");
            else if (!frontendUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                problems.Add("Frontend:BaseUrl must start with https:// in production.");

            // ── Unsafe values ──
            var allowedHosts = config["AllowedHosts"];
            if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Trim() == "*")
                problems.Add("AllowedHosts must list your real host names (for example api.yourdomain.com), not '*'.");

            var sameSite = config["Auth:CookieSameSite"];
            if (string.Equals(sameSite, "None", StringComparison.OrdinalIgnoreCase))
                problems.Add("Auth:CookieSameSite must be Lax or Strict in production ('None' is for local development only).");

            if (config.GetValue<bool>("Email:LogOnly"))
                problems.Add("Email:LogOnly must be false in production, or no emails would be sent.");

            if (problems.Count > 0)
            {
                // One exception, one message listing everything wrong, so you fix it in one pass.
                throw new InvalidOperationException(
                    "The app cannot start because its production configuration is incomplete or unsafe:" +
                    Environment.NewLine + " - " + string.Join(Environment.NewLine + " - ", problems));
            }

            // ── Things worth a warning, but not worth refusing to start ──
            if (stripeKey!.StartsWith("sk_test_"))
                logger.LogWarning("Stripe is using TEST keys. No real payments will be taken.");

            if (string.IsNullOrEmpty(config["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
                logger.LogWarning("APPLICATIONINSIGHTS_CONNECTION_STRING is not set, so no logs or alerts will reach Application Insights.");
        }
    }
}