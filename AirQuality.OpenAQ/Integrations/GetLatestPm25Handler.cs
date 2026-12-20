using AirQuality.OpenAQ.Contracts;
using AirQuality.OpenAQ.Data;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace AirQuality.OpenAQ.Integrations
{
    // The map shows one modelled PM2.5 reading per capital city (Open-Meteo), not OpenAQ stations:
    // OpenAQ pages stations by id, which clusters them in a few countries and rate-limits at 60 requests a minute.
    // The snapshot lives in the database, so it survives restarts and is shared by instances; if Open-Meteo is down the last one is served.
    internal class GetLatestPm25Handler(OpenMeteoService openMeteo, OpenAQDbContext db) : ICommandHandler<GetLatestPm25Command, List<MapPointDTO>>
    {
        private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

        private sealed record Capital(string Name, string Country, double Lat, double Lon);

        private static readonly Lazy<List<Capital>> Capitals = new(() =>
        {
            using var stream = typeof(GetLatestPm25Handler).Assembly.GetManifestResourceStream("AirQuality.OpenAQ.capitals.json")!;
            return JsonSerializer.Deserialize<List<Capital>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        });

        public async Task<List<MapPointDTO>> ExecuteAsync(GetLatestPm25Command command, CancellationToken ct)
        {
            var rows = await db.CapitalPm25.AsNoTracking().ToListAsync(ct);
            if (rows.Count == 0 || DateTime.UtcNow - rows.Min(r => r.FetchedAt) > MaxAge)
            {
                try
                {
                    rows = await Refresh(ct);
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    // keep serving the stale rows (empty on a first run)
                }
            }
            return rows.Select(r => new MapPointDTO { Name = r.Name, Country = r.Country, Latitude = r.Latitude, Longitude = r.Longitude, Value = r.Value }).ToList();
        }

        private async Task<List<CapitalPm25>> Refresh(CancellationToken ct)
        {
            var capitals = Capitals.Value;
            var values = await openMeteo.GetCurrentPm25Async(capitals.Select(c => (c.Lat, c.Lon)).ToList(), ct);
            var now = DateTime.UtcNow;
            var rows = capitals
                .Zip(values, (c, v) => (c, v))
                .Where(x => x.v.HasValue)
                .Select(x => new CapitalPm25 { Name = x.c.Name, Country = x.c.Country, Latitude = x.c.Lat, Longitude = x.c.Lon, Value = x.v!.Value, FetchedAt = now })
                .ToList();
            if (rows.Count == 0)
                return rows;
            db.CapitalPm25.RemoveRange(db.CapitalPm25);
            db.CapitalPm25.AddRange(rows);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            return rows;
        }
    }
}
