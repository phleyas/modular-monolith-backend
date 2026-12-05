using AirQuality.OpenAQ.Contracts;

namespace AirQuality.Api.Endpoints
{
    public class MeasurementsResponse
    {
        public List<HourlyMeasurementDTO> Measurements { get; set; } = [];
    }
}
