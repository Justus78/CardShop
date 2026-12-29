using api.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace api.Controllers
{
    // DEVELOPMENT-ONLY testing helpers. Outside Development every action returns 404,
    // as if the controller did not exist, so nothing here can be used against production.
    // Admin-only as well, as a second lock.
    [ApiController]
    [Route("api/dev")]
    [Authorize(Roles = "Admin")]
    public class DevToolsController : ControllerBase
    {
        private readonly IOrderService _orderService;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<DevToolsController> _logger;

        public DevToolsController(IOrderService orderService, IWebHostEnvironment env, ILogger<DevToolsController> logger)
        {
            _orderService = orderService;
            _env = env;
            _logger = logger;
        }

        // Runs the abandoned-order sweep RIGHT NOW instead of waiting for the timer.
        // olderThanMinutes = 0 means "every Pending order, however new". The sweep still
        // asks Stripe first: an order that was actually paid is completed, not cancelled.
        // Example: POST api/dev/expire-pending-orders?olderThanMinutes=0
        [HttpPost("expire-pending-orders")]
        public async Task<IActionResult> ExpirePendingOrders([FromQuery] int olderThanMinutes = 0)
        {
            if (!_env.IsDevelopment()) return NotFound();

            if (olderThanMinutes < 0) olderThanMinutes = 0;

            _logger.LogWarning("DEV TOOL: manual sweep of Pending orders older than {Minutes} minute(s).", olderThanMinutes);

            var released = await _orderService.ExpireStaleOrdersAsync(TimeSpan.FromMinutes(olderThanMinutes));
            return Ok(new { released });
        }
    }
}