using AirQuality.OpenAQ.Contracts;
using FastEndpoints;

namespace AirQuality.OpenAQ.Integrations
{
    internal class GetHourlyMeasurementsBySensorIdHandler : ICommandHandler<GetHourlyMeasurementsBySensorIdCommand, List<HourlyMeasurementDTO>>
    {
        private readonly IOpenAQService _openAQService;

        public GetHourlyMeasurementsBySensorIdHandler(IOpenAQService openAQService)
        {
            _openAQService = openAQService;
        }

        public async Task<List<HourlyMeasurementDTO>> ExecuteAsync(GetHourlyMeasurementsBySensorIdCommand command, CancellationToken ct)
        {
            var to = command.To?.ToUniversalTime() ?? DateTime.UtcNow;
            var from = to.AddHours(-command.Hours);
            var response = await _openAQService.GetHourlyMeasurementsBySensorIdAsync(command.SensorId, from, to);
            return response?.Results?
                .OrderBy(m => m.Period?.DatetimeFrom?.Utc)
                .ToList() ?? [];
        }
    }
}
