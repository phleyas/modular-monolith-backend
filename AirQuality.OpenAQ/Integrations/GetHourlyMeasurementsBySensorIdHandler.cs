using AirQuality.OpenAQ.Contracts;
using FastEndpoints;

namespace AirQuality.OpenAQ.Integrations
{
    internal class GetHourlyMeasurementsBySensorIdHandler : ICommandHandler<GetHourlyMeasurementsBySensorIdCommand, List<HourlyMeasurementDTO>>
    {
        private readonly IOpenAQService _openAQService;
        private readonly OpenMeteoService _openMeteoService;

        public GetHourlyMeasurementsBySensorIdHandler(IOpenAQService openAQService, OpenMeteoService openMeteoService)
        {
            _openMeteoService = openMeteoService;
            _openAQService = openAQService;
        }

        public async Task<List<HourlyMeasurementDTO>> ExecuteAsync(GetHourlyMeasurementsBySensorIdCommand command, CancellationToken ct)
        {
            var to = command.To?.ToUniversalTime() ?? DateTime.UtcNow;
            var from = to.AddHours(-command.Hours);
            if (OpenMeteoService.IsOpenMeteoId(command.SensorId))
                return await _openMeteoService.GetHourlyMeasurementsAsync(command.SensorId, from, to, ct);

            var response = await _openAQService.GetHourlyMeasurementsBySensorIdAsync(command.SensorId, from, to);
            return response?.Results?
                .OrderBy(m => m.Period?.DatetimeFrom?.Utc)
                .ToList() ?? [];
        }
    }
}
