using AirQuality.OpenAQ.Contracts;
using FastEndpoints;
using Microsoft.Extensions.Caching.Memory;
using System.Reflection;
using System.Text.Json;

namespace AirQuality.OpenAQ.Integrations
{
    // The map shows one modelled PM2.5 reading per capital city (Open-Meteo), not OpenAQ stations:
    // OpenAQ pages stations by id, which clusters them in a few countries and rate-limits at 60 requests a minute.
    internal class GetLatestPm25Handler(OpenMeteoService openMeteo, IMemoryCache cache) : ICommandHandler<GetLatestPm25Command, List<MapPointDTO>>
    {
        private sealed record Capital(string Name, string Country, double Lat, double Lon);

        private static readonly Lazy<List<Capital>> Capitals = new(() =>
        {
            using var stream = typeof(GetLatestPm25Handler).Assembly.GetManifestResourceStream("AirQuality.OpenAQ.capitals.json")!;
            return JsonSerializer.Deserialize<List<Capital>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        });

        public async Task<List<MapPointDTO>> ExecuteAsync(GetLatestPm25Command command, CancellationToken ct)
        {
            // Same snapshot for every visitor; model values change hourly.
            var cached = await cache.GetOrCreateAsync("capitals-pm25", async entry =>
            {
                var capitals = Capitals.Value;
                var values = await openMeteo.GetCurrentPm25Async(capitals.Select(c => (c.Lat, c.Lon)).ToList(), ct);
                var points = capitals
                    .Zip(values, (c, v) => (c, v))
                    .Where(x => x.v.HasValue)
                    .Select(x => new MapPointDTO { Name = x.c.Name, Country = x.c.Country, Latitude = x.c.Lat, Longitude = x.c.Lon, Value = x.v!.Value })
                    .ToList();
                entry.AbsoluteExpirationRelativeToNow = points.Count > 0 ? TimeSpan.FromMinutes(30) : TimeSpan.FromSeconds(30);
                return points;
            });
            return cached ?? [];
        }
    }
}
