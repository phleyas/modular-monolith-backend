using AirQuality.OpenAQ.Contracts;
using AirQuality.OpenAQ.Data;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace AirQuality.OpenAQ.Integrations
{
    internal class GetHourlyMeasurementsBySensorIdHandler : ICommandHandler<GetHourlyMeasurementsBySensorIdCommand, List<HourlyMeasurementDTO>>
    {
        private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

        private readonly IOpenAQService _openAQService;
        private readonly OpenMeteoService _openMeteoService;
        private readonly OpenAQDbContext _db;

        public GetHourlyMeasurementsBySensorIdHandler(IOpenAQService openAQService, OpenMeteoService openMeteoService, OpenAQDbContext db)
        {
            _openMeteoService = openMeteoService;
            _openAQService = openAQService;
            _db = db;
        }

        public async Task<List<HourlyMeasurementDTO>> ExecuteAsync(GetHourlyMeasurementsBySensorIdCommand command, CancellationToken ct)
        {
            var to = command.To?.ToUniversalTime() ?? DateTime.UtcNow;
            var from = to.AddHours(-command.Hours);
            if (OpenMeteoService.IsOpenMeteoId(command.SensorId))
                return await GetOpenMeteoAsync(command.SensorId, from, to, ct);

            var response = await _openAQService.GetHourlyMeasurementsBySensorIdAsync(command.SensorId, from, to);
            return response?.Results?
                .OrderBy(m => m.Period?.DatetimeFrom?.Utc)
                .ToList() ?? [];
        }

        // Open-Meteo is a model with hourly steps, so the response for a sensor and hour range is stored and reused for 30 minutes;
        // if Open-Meteo fails, the stale copy is served.
        private async Task<List<HourlyMeasurementDTO>> GetOpenMeteoAsync(int sensorId, DateTime from, DateTime to, CancellationToken ct)
        {
            var key = $"{sensorId}|{from:yyyyMMddHH}|{to:yyyyMMddHH}";
            var row = await _db.OpenMeteoHourlyCache.FirstOrDefaultAsync(c => c.Key == key, ct);
            if (row is not null && DateTime.UtcNow - row.FetchedAt <= MaxAge)
                return JsonSerializer.Deserialize<List<HourlyMeasurementDTO>>(row.Json) ?? [];

            try
            {
                var fresh = await _openMeteoService.GetHourlyMeasurementsAsync(sensorId, from, to, ct);
                if (row is null)
                {
                    row = new OpenMeteoHourlyCache { Key = key };
                    _db.OpenMeteoHourlyCache.Add(row);
                }
                row.Json = JsonSerializer.Serialize(fresh);
                row.FetchedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(ct);
                return fresh;
            }
            catch (Exception e) when (row is not null && e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return JsonSerializer.Deserialize<List<HourlyMeasurementDTO>>(row.Json) ?? [];
            }
        }
    }
}
