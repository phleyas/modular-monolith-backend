namespace AirQuality.Api.Endpoints
{
    public class MeasurementsRequest
    {
        public int? SensorId { get; set; }
        public int Hours { get; set; } = 8;
        public DateTime? To { get; set; }
    }
}
