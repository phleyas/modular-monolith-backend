using FastEndpoints;

namespace AirQuality.OpenAQ.Contracts
{
    public class GetHourlyMeasurementsBySensorIdCommand : ICommand<List<HourlyMeasurementDTO>>
    {
        public int SensorId { get; set; }
        public int Hours { get; set; }
        public DateTime? To { get; set; }
    }
}
