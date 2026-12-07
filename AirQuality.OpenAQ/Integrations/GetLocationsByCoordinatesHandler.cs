using AirQuality.OpenAQ.Contracts;
using AirQuality.OpenAQ.Data;
using FastEndpoints;
using Microsoft.Extensions.Logging;

namespace AirQuality.OpenAQ.Integrations
{
    internal class GetLocationsByCoordinatesHandler : ICommandHandler<GetLocationsByCoordinatesCommand, List<LocationDTO>>
    {
        private readonly IOpenAQService _openAQService;
        private readonly ILocationsRepository _locationsRepository;
        private readonly ILogger<GetLocationsByCoordinatesHandler> _logger;

        public GetLocationsByCoordinatesHandler(IOpenAQService openAQService, ILocationsRepository locationsRepository, ILogger<GetLocationsByCoordinatesHandler> logger)
        {
            _openAQService = openAQService;
            _locationsRepository = locationsRepository;
            _logger = logger;
        }
        public async Task<List<LocationDTO>> ExecuteAsync(GetLocationsByCoordinatesCommand command, CancellationToken ct)
        {
            if (!command.latitude.HasValue || !command.longuitude.HasValue)
                return [];

            var lat = command.latitude.Value;
            var lon = command.longuitude.Value;

            // radius in meters 
            var radiusMeters = command.radius ?? 10000;

            // OpenAQ stations first (real measurements), then the Open-Meteo model estimate for the same place.
            var locations = await GetOpenAQLocationsAsync(lat, lon, radiusMeters, command.limit, ct);
            locations.Add(OpenMeteoService.GetLocation(lat, lon, command.name));
            return locations;
        }

        private async Task<List<LocationDTO>> GetOpenAQLocationsAsync(double lat, double lon, int radiusMeters, int? limit, CancellationToken ct)
        {
            // Saved Open-Meteo rows are excluded: the handler always adds a fresh one, and they must not mask OpenAQ.
            var cached = (await _locationsRepository.GetLocationsByCoordinatesAsync(lat, lon, radiusMeters, null))
                .Where(l => !OpenMeteoService.IsOpenMeteoId(l.Id))
                .Take(limit is > 0 ? limit.Value : int.MaxValue)
                .ToList();
            if (cached.Count > 0)
                return cached;

            OpenAQResponse<LocationDTO>? api;
            try
            {
                api = await _openAQService.GetLocationsByCoordinatesAsync(lat, lon, radiusMeters, limit);
            }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                _logger.LogWarning(e, "OpenAQ unavailable, returning only the Open-Meteo location");
                return [];
            }
            if (api?.Results is null)
                return [];
            foreach (var location in api.Results)
            {
                location.LastUpdate = DateTime.UtcNow;
            }
            return api.Results;
        }
    }
}
