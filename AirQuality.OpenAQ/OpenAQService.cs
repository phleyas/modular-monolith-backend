using AirQuality.OpenAQ.Contracts;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace AirQuality.OpenAQ
{
    internal class OpenAQService : IOpenAQService
    {
        private const string DeserializationErrorMessage = "Error deserializing OpenAQ response: {Body}";

        private readonly HttpClient _httpClient;
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly ILogger<OpenAQService> _logger;

        public OpenAQService(HttpClient httpClient, ILogger<OpenAQService> logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            };
        }

        public Task<OpenAQResponse<LocationDTO>?> GetLocationsByCoordinatesAsync(double? latitude = 50.962838000069745, double? longuitude = 7.004604999927973, int? radius = 10000, int? limit = 10) =>
            GetAsync<LocationDTO>($"locations?limit={limit}&coordinates={latitude?.ToString(CultureInfo.InvariantCulture)},{longuitude?.ToString(CultureInfo.InvariantCulture)}&radius={radius}");

        public Task<OpenAQResponse<LocationDTO>?> GetLocationsByIdAsync(int id) =>
            GetAsync<LocationDTO>($"locations/{id}");

        public Task<OpenAQResponse<SensorDTO>?> GetSensorsByLocationIdAsync(int id) =>
            GetAsync<SensorDTO>($"locations/{id}/sensors");

        public Task<OpenAQResponse<HourlyMeasurementDTO>?> GetHourlyMeasurementsBySensorIdAsync(int sensorId, DateTime fromUtc, DateTime toUtc)
        {
            const string format = "yyyy-MM-ddTHH:mm:ssZ";
            var from = Uri.EscapeDataString(fromUtc.ToUniversalTime().ToString(format, CultureInfo.InvariantCulture));
            var to = Uri.EscapeDataString(toUtc.ToUniversalTime().ToString(format, CultureInfo.InvariantCulture));
            return GetAsync<HourlyMeasurementDTO>($"sensors/{sensorId}/hours?datetime_from={from}&datetime_to={to}&limit=100");
        }

        public Task<OpenAQResponse<ParameterDTO>?> GetParametersAsync(int? id) =>
            GetAsync<ParameterDTO>(id.HasValue ? $"parameters/{id}" : "parameters");

        // Non-404 failures throw HttpRequestException, which Program.cs maps to 502, so an OpenAQ outage isn't reported as "nothing found".
        private async Task<OpenAQResponse<T>?> GetAsync<T>(string url)
        {
            using var response = await _httpClient.GetAsync(url);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();
            try
            {
                return JsonSerializer.Deserialize<OpenAQResponse<T>>(json, _jsonOptions);
            }
            catch (Exception e)
            {
                _logger.LogError(e, DeserializationErrorMessage, json.Length > 500 ? json[..500] : json);
                return null;
            }
        }
    }
}
