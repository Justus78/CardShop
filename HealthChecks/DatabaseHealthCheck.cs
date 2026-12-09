using CardShop.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace api.HealthChecks
{
    // Reports whether the app can reach its database. It replaces the check from the
    // Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore NuGet package, whose
    // newest release no longer matches a .NET 8 project. Health checks themselves are part
    // of ASP.NET Core, so this needs no package at all.
    public class DatabaseHealthCheck : IHealthCheck
    {
        private readonly ApplicationDbContext _context;

        public DatabaseHealthCheck(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                // Your database connection is set to retry up to 5 times when it fails
                // (EnableRetryOnFailure). Without a time limit, a database that is down could
                // keep this check waiting close to a minute before it answered. Five seconds
                // is plenty to find out whether the database is up.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));

                // CanConnectAsync opens a connection and returns false if it can't. It does
                // not read any of your data.
                return await _context.Database.CanConnectAsync(timeout.Token)
                    ? HealthCheckResult.Healthy("The database is reachable.")
                    : HealthCheckResult.Unhealthy("The database cannot be reached.");
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy("The database check failed.", ex);
            }
        }
    }
}