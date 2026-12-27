using api.Extensions;
using api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;

namespace api.Controllers
{
    [ApiController]
    [Route("api/sets")]
    // ADMIN-ONLY BY DEFAULT: every action in this controller requires the Admin role
    // unless it is explicitly marked [AllowAnonymous]. That way an action added later
    // is protected without anyone having to remember to protect it.
    [Authorize(Roles = "Admin")]
    public class SetsController : ControllerBase
    {
        private readonly ISetService _setService;
        private readonly ILogger<SetsController> _logger;

        // The controller no longer takes ApplicationDbContext: all data access
        // goes through the service, like the rest of the API.
        public SetsController(ISetService setService, ILogger<SetsController> logger)
        {
            _setService = setService;
            _logger = logger;
        }

        // A sync calls Scryfall and rewrites about a thousand rows, so it is admin-only,
        // logged with who started it, and the service refuses to run two at once (409).
        // If Scryfall is unreachable the service throws a 502 with a clear message.
        [HttpPost("sync")]
        public async Task<IActionResult> SyncSets()
        {
            _logger.LogInformation("Admin {AdminId} started a Scryfall set sync.",
                User.FindFirstValue(ClaimTypes.NameIdentifier));

            await _setService.SyncSetsAsync();
            return Ok("Sets synchronized with Scryfall.");
        }

        // PUBLIC: visitors browse and filter by set before they log in. [AllowAnonymous]
        // overrides the class-level Admin requirement. Fast path, in order:
        //  1. the list is cached in memory (SetService) and already slimmed down;
        //  2. the response is compressed (Program.cs), roughly 10x smaller on the wire;
        //  3. browsers keep a copy for 5 minutes (Cache-Control) without asking at all;
        //  4. after that they ask "has it changed?" with If-None-Match, and get an empty
        //     304 response if the ETag still matches.
        [AllowAnonymous]
        [EnableRateLimiting(RateLimitingExtensions.PublicReadsPolicy)]
        [HttpGet]
        public async Task<IActionResult> GetSets()
            => CachedList(await _setService.GetAllAsync(), maxAgeSeconds: 300);

        // Same, but only sets that have in-stock products: the one to use for a
        // customer-facing "filter by set" dropdown.
        [AllowAnonymous]
        [EnableRateLimiting(RateLimitingExtensions.PublicReadsPolicy)]
        [HttpGet("available")]
        public async Task<IActionResult> GetAvailableSets()
            => CachedList(await _setService.GetAvailableAsync(), maxAgeSeconds: 60);

        private IActionResult CachedList(SetList list, int maxAgeSeconds)
        {
            // "public" is safe: this data is identical for everyone and contains nothing private.
            Response.Headers.CacheControl = $"public, max-age={maxAgeSeconds}";
            Response.Headers.ETag = list.ETag;

            if (Request.Headers.IfNoneMatch.Contains(list.ETag))
            {
                return StatusCode(StatusCodes.Status304NotModified);
            }

            return Ok(list.Items);
        }
    }

}