using api.DTOs.Sets;
using api.Exceptions;
using api.Models;
using CardShop.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace api.Services
{

    public interface ISetService
    {
        Task SyncSetsAsync();

        // The FULL Scryfall set list (admin use) and only the sets that have products
        // (customer use). Each comes with an ETag so browsers can skip re-downloading.
        Task<SetList> GetAllAsync();
        Task<SetList> GetAvailableAsync();
    }

    // A cached list of sets plus a fingerprint of its content, used as the HTTP ETag.
    // Only the fields the front end needs to show a set. The full entity (and any
    // extra columns) stays on the server, which keeps the JSON small.
    public record SetSummary(int Id, string? Code, string? Name, string? IconUrl, DateTime? ReleasedAt);

    public record SetList(List<SetSummary> Items, string ETag);

    public class SetService : ISetService
    {
        private const string ScryfallSetsUrl = "https://api.scryfall.com/sets";

        // Shared by every instance in this process, so two sync requests at the same time
        // can't both insert the same new sets. (The service itself is created per request,
        // which is why the lock has to be static.) If the app ever runs on several servers,
        // a unique index on Sets.Code is what protects against duplicates across them.
        private static readonly SemaphoreSlim SyncLock = new(1, 1);

        // The public set list is cached, because it is read on every page by anonymous
        // visitors but only changes when an admin runs a sync.
        private const string SetsCacheKey = "sets:all";
        private static readonly TimeSpan SetsCacheDuration = TimeSpan.FromMinutes(10);

        // The list of sets that have products. Kept short on purpose (see GetAvailableAsync).
        private const string AvailableSetsCacheKey = "sets:available";
        private static readonly TimeSpan AvailableSetsCacheDuration = TimeSpan.FromSeconds(60);

        private readonly HttpClient _httpClient;
        private readonly ApplicationDbContext _context;
        private readonly IMemoryCache _cache;
        private readonly ILogger<SetService> _logger;

        public SetService(HttpClient httpClient, ApplicationDbContext context, IMemoryCache cache, ILogger<SetService> logger)
        {
            _httpClient = httpClient;
            _context = context;
            _cache = cache;
            _logger = logger;
        }

        public async Task SyncSetsAsync()
        {
            // Wait(0) = "don't wait": if a sync is already running, refuse immediately.
            // ConflictException becomes a 409 through the global exception middleware.
            if (!await SyncLock.WaitAsync(0))
            {
                throw new ConflictException("A set sync is already running. Please wait for it to finish.");
            }

            try
            {
                var response = await FetchSetsFromScryfallAsync();

                // ONE query for the existing sets, then matching happens in memory.
                // Before, every set from Scryfall (about a thousand) caused its own
                // database round trip.
                var existingSets = await _context.Sets.ToListAsync();

                var existingByCode = existingSets
                    .Where(x => !string.IsNullOrEmpty(x.Code))
                    .GroupBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var duplicateRows = existingSets.Count(x => !string.IsNullOrEmpty(x.Code)) - existingByCode.Count;
                if (duplicateRows > 0)
                {
                    _logger.LogWarning(
                        "The Sets table contains {DuplicateRows} duplicate set code row(s). Only the first of each is updated. " +
                        "A unique index on Sets.Code would prevent this.",
                        duplicateRows);
                }

                var added = 0;
                var updated = 0;

                foreach (var s in response.Data!)
                {
                    if (string.IsNullOrWhiteSpace(s.Code)) continue;

                    if (!existingByCode.TryGetValue(s.Code, out var existing))
                    {
                        var newSet = new Set
                        {
                            Code = s.Code,
                            Name = s.Name,
                            IconUrl = s.IconSvgUri,
                            ReleasedAt = s.ReleasedAt
                        };

                        _context.Sets.Add(newSet);

                        // Also remember it, so the same code appearing twice in one
                        // response can't be inserted twice.
                        existingByCode[s.Code] = newSet;
                        added++;
                    }
                    else if (existing.Name != s.Name ||
                             existing.IconUrl != s.IconSvgUri ||
                             existing.ReleasedAt != s.ReleasedAt)
                    {
                        existing.Name = s.Name;
                        existing.IconUrl = s.IconSvgUri;
                        existing.ReleasedAt = s.ReleasedAt;
                        updated++;
                    }
                }

                await _context.SaveChangesAsync();

                // Drop the cached list so the next visitor sees the new data straight away
                // instead of waiting for the cache to expire.
                _cache.Remove(SetsCacheKey);
                _cache.Remove(AvailableSetsCacheKey); // also built from the Sets table

                _logger.LogInformation(
                    "Scryfall set sync finished: {Added} added, {Updated} updated, {Total} sets received.",
                    added, updated, response.Data!.Count);
            }
            finally
            {
                SyncLock.Release();
            }
        }

        // Read by anonymous visitors on every page, so it is cached in memory. The list is
        // projected to a slim shape (SetSummary) and its ETag is computed ONCE, when the
        // list is built, not on every request.
        public Task<SetList> GetAllAsync() =>
            GetOrBuildAsync(SetsCacheKey, SetsCacheDuration, () => _context.Sets.AsNoTracking());

        // Only the sets that have at least one in-stock product. This is the list a
        // customer-facing filter should use: it is usually a few dozen sets, not ~1000.
        // Cached for a short time because stock changes as orders come in.
        public Task<SetList> GetAvailableAsync() =>
            GetOrBuildAsync(AvailableSetsCacheKey, AvailableSetsCacheDuration, () =>
            {
                var cardSets = _context.Products
                    .Where(p => p.StockQuantity > 0 && p.CardDetails != null)
                    .Select(p => p.CardDetails!.SetName);

                var sealedSets = _context.Products
                    .Where(p => p.StockQuantity > 0 && p.SealedProductDetails != null)
                    .Select(p => p.SealedProductDetails!.SetName);

                var names = cardSets.Union(sealedSets);

                return _context.Sets.AsNoTracking().Where(s => names.Contains(s.Name));
            });

        private async Task<SetList> GetOrBuildAsync(string cacheKey, TimeSpan duration, Func<IQueryable<Set>> buildQuery)
        {
            if (_cache.TryGetValue(cacheKey, out SetList? cached) && cached != null)
            {
                return cached;
            }

            // Select(...) makes SQL return only these 5 columns.
            var items = await buildQuery()
                .OrderByDescending(s => s.ReleasedAt)
                .Select(s => new SetSummary(s.Id, s.Code, s.Name, s.IconUrl, s.ReleasedAt))
                .ToListAsync();

            // The ETag is a fingerprint of the content: it changes only when the data does.
            var json = JsonSerializer.SerializeToUtf8Bytes(items);
            var etag = "\"" + Convert.ToHexString(SHA256.HashData(json))[..32] + "\"";

            var result = new SetList(items, etag);
            _cache.Set(cacheKey, result, duration);

            _logger.LogInformation("Set list '{CacheKey}' loaded from the database and cached ({Count} sets).", cacheKey, items.Count);
            return result;
        }

        // Calls Scryfall and turns every way it can fail into one clear 502, with the
        // technical detail in the logs instead of in the response.
        private async Task<ScryfallResponse> FetchSetsFromScryfallAsync()
        {
            string json;

            try
            {
                using var httpResponse = await _httpClient.GetAsync(ScryfallSetsUrl);
                json = await httpResponse.Content.ReadAsStringAsync();

                if (!httpResponse.IsSuccessStatusCode)
                {
                    // The body can be a big HTML error page, so only an excerpt is logged.
                    _logger.LogError("Scryfall returned {StatusCode} while syncing sets: {BodyExcerpt}",
                        (int)httpResponse.StatusCode, json.Length > 300 ? json[..300] : json);

                    throw new ExternalServiceException("Scryfall returned an error. Please try again later.");
                }
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Could not reach Scryfall while syncing sets.");
                throw new ExternalServiceException("Could not reach Scryfall right now. Please try again later.");
            }
            catch (TaskCanceledException ex)
            {
                // HttpClient reports a timeout as a cancelled task.
                _logger.LogError(ex, "The request to Scryfall timed out while syncing sets.");
                throw new ExternalServiceException("Scryfall took too long to respond. Please try again later.");
            }

            ScryfallResponse? response;
            try
            {
                response = JsonSerializer.Deserialize<ScryfallResponse>(json);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex, "Scryfall returned a response that could not be read while syncing sets.");
                throw new ExternalServiceException("Scryfall returned an unexpected response. Please try again later.");
            }

            if (response?.Data == null)
            {
                _logger.LogError("Scryfall's set list was empty or in an unexpected format.");
                throw new ExternalServiceException("Scryfall returned an unexpected response. Please try again later.");
            }

            return response;
        }
    }

}