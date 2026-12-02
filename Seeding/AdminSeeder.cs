using CardShop.Models;
using Microsoft.AspNetCore.Identity;

namespace api.Seeding
{
    // Creates the FIRST admin account when the app starts, if no admin exists yet.
    //
    // Why this replaced the HasData admin in the DbContext:
    //  - It reads its settings when the app RUNS, not when a migration is generated, so no
    //    password hash or personal email ends up in your migration files or git history.
    //  - A missing setting logs a warning and carries on, instead of crashing every
    //    database request the way .ToUpper() on a null username did.
    //  - It goes through UserManager, so the password is checked against your password
    //    rules and the account gets normal Identity defaults (including lockout).
    //  - It is safe to run on every start: once an admin exists, it does nothing.
    public static class AdminSeeder
    {
        private const string AdminRole = "Admin";
        private const string UserRole = "User";

        public static async Task SeedAsync(IServiceProvider services)
        {
            using var scope = services.CreateScope();
            var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AdminSeeder");

            // A seeding problem should never stop the whole app from starting (for example if
            // the database is briefly unreachable). It is logged loudly instead.
            try
            {
                var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
                var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

                // The roles are also seeded by the migrations. This only fills the gap if
                // one is ever missing, because registration fails without the "User" role.
                foreach (var role in new[] { AdminRole, UserRole })
                {
                    if (!await roleManager.RoleExistsAsync(role))
                    {
                        await roleManager.CreateAsync(new IdentityRole(role));
                        logger.LogInformation("Created the missing role {Role}.", role);
                    }
                }

                var existingAdmins = await userManager.GetUsersInRoleAsync(AdminRole);
                if (existingAdmins.Count > 0)
                {
                    return; // an admin already exists: nothing to do
                }

                var username = config["AdminUser:Username"];
                var email = config["AdminUser:Email"];
                var password = config["AdminUser:Password"];

                if (string.IsNullOrWhiteSpace(username) ||
                    string.IsNullOrWhiteSpace(email) ||
                    string.IsNullOrWhiteSpace(password))
                {
                    logger.LogWarning(
                        "There is no admin account and the AdminUser settings (Username, Email, Password) are not all set, " +
                        "so none was created. In Azure these are the app settings AdminUser__Username, AdminUser__Email and AdminUser__Password.");
                    return;
                }

                var admin = new ApplicationUser
                {
                    UserName = username,
                    Email = email,
                    EmailConfirmed = true // so the admin can log in without an email round trip
                };

                var created = await userManager.CreateAsync(admin, password);
                if (!created.Succeeded)
                {
                    // The errors say what is wrong (for example the password breaks the password
                    // rules). They never contain the password itself.
                    logger.LogError("Could not create the initial admin account: {Errors}",
                        string.Join("; ", created.Errors.Select(e => e.Description)));
                    return;
                }

                var roleAdded = await userManager.AddToRoleAsync(admin, AdminRole);
                if (!roleAdded.Succeeded)
                {
                    logger.LogError("Created admin account {Username} but could not give it the Admin role: {Errors}",
                        username, string.Join("; ", roleAdded.Errors.Select(e => e.Description)));
                    return;
                }

                logger.LogInformation(
                    "Created the initial admin account {Username}. Once you can log in, remove the AdminUser__Password setting.",
                    username);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Admin seeding failed. The app will keep running without it.");
            }
        }
    }
}